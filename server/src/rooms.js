'use strict';

/**
 * Room state management for Salem 1692 multiplayer.
 *
 * Each room represents one active game session identified by a 4-letter code.
 * Rooms track the host socket, player sockets (with display names and IDs),
 * and mirror sockets. All state is in-memory — add Redis adapter later if
 * horizontal scaling is needed.
 */

/** @type {Map<string, Room>} */
const rooms = new Map();

/**
 * @typedef {Object} PlayerEntry
 * @property {string|null} socketId    - null while the seat is reserved (player disconnected)
 * @property {string} displayName
 * @property {string} playerId  - e.g. 'p0', 'p1', 'p2'
 * @property {string} token     - seat secret; the ONLY thing that authorizes a rejoin
 * @property {boolean} connected
 */

/**
 * @typedef {Object} Room
 * @property {string}        code
 * @property {string|null}   hostSocketId  - null while the ROOM is reserved (host disconnected)
 * @property {string}        hostToken     - host seat secret; the ONLY thing that authorizes rejoin_host
 * @property {boolean}       hostConnected
 * @property {number|null}   hostLeftAt    - Date.now() when the host socket dropped
 * @property {PlayerEntry[]} players
 * @property {string[]}      mirrors       - socket IDs only
 * @property {number}        protocolVersion - the HOST's wire version; joiners are compared to it
 * @property {number}        nextPlayerId  - counter for ID assignment
 * @property {number}        createdAt     - Date.now() at creation
 */

const crypto = require('crypto');

/**
 * How long a room survives with no host before it is destroyed for good.
 *
 * It cannot be forever: a reserved room holds its 4-letter code out of circulation and pins every
 * phone on a "waiting for the host" screen, so an abandoned game would strand its players rather
 * than telling them it is over. It cannot be short either — the window exists precisely because an
 * Android host gets backgrounded by a phone call or a screen lock, which is tens of seconds.
 *
 * ⚠ Coming back is only useful while the HOST PROCESS LIVED. Unity holds the entire game state in
 * memory, so an app that was killed and relaunched has nothing to resume with — it would reconnect
 * into a room whose board it no longer knows. Two minutes is well past any backgrounding and well
 * short of an app restart being plausible.
 */
const HOST_GRACE_MS = 120000;

// Characters used for room codes (no ambiguous letters like O/0, I/1)
const CODE_CHARS = 'ABCDEFGHJKLMNPQRSTUVWXYZ';

/**
 * Generate a 4-letter room code that is not already in use.
 * @returns {string}
 */
function generateRoomCode() {
  let code;
  do {
    code = '';
    for (let i = 0; i < 4; i++) {
      code += CODE_CHARS[Math.floor(Math.random() * CODE_CHARS.length)];
    }
  } while (rooms.has(code));
  return code;
}

/**
 * Create a new room with the given socket as host.
 * @param {string} hostSocketId
 * @param {number} [protocolVersion=1] - the host's wire version (see src/protocol.js)
 * @returns {string} The room code
 */
function createRoom(hostSocketId, protocolVersion = 1) {
  const code = generateRoomCode();
  rooms.set(code, {
    code,
    hostSocketId,
    // 🔴 The HOST seat secret, and the same argument as the player token: the room CODE is public —
    // it is printed in large type on a television — so it can never be what proves you are the
    // host. Without this, anyone who read the code off the TV could claim the room on their own
    // device and start driving the game. Sent to the host socket alone in `room_created`, never
    // broadcast, never given to a player or a mirror, never logged.
    hostToken: crypto.randomBytes(16).toString('hex'),
    hostConnected: true,
    hostLeftAt: null,
    reapTimer: null,
    // The host is the REFERENCE every joiner is checked against — it is the build that cannot be
    // updated from here, so the room speaks whatever it speaks and clients must match.
    protocolVersion,
    players: [],
    mirrors: [],
    nextPlayerId: 0,
    createdAt: Date.now(),
  });
  return code;
}

/**
 * Add a player to an existing room.
 * @param {string} code         - Room code
 * @param {string} socketId     - Player's socket ID
 * @param {string} displayName  - Player's chosen display name
 * @returns {{ playerId: string, token: string }|null} The seat, or null if room not found
 */
function joinRoomAsPlayer(code, socketId, displayName) {
  const room = rooms.get(code);
  if (!room) return null;

  const playerId = `p${room.nextPlayerId++}`;
  // 🔴 The seat secret. playerId is PUBLIC (it is in every game_state_update), so it cannot be what
  // proves ownership of a seat — without this, any player could reclaim any seat and be sent that
  // seat's private_state. Cryptographically random, never broadcast, never sent to the host.
  const token = crypto.randomBytes(16).toString('hex');
  room.players.push({ socketId, displayName, playerId, token, connected: true });
  return { playerId, token };
}

/**
 * Reclaim a reserved seat on a NEW socket.
 *
 * Returns null for every failure — unknown room, unknown seat, wrong token — so the caller cannot
 * tell them apart and the event cannot be used to enumerate seats.
 *
 * @param {string} code
 * @param {string} playerId
 * @param {string} token
 * @param {string} socketId  - the new socket
 * @returns {{ playerId: string, displayName: string, token: string, previousSocketId: string|null }|null}
 */
function reclaimSeat(code, playerId, token, socketId) {
  const room = rooms.get(code);
  if (!room) return null;

  const entry = room.players.find(p => p.playerId === playerId);
  if (!entry) return null;

  // Constant-time compare: a length-safe equality check on a secret, so a timing difference cannot
  // leak how much of a guessed token was correct.
  const a = Buffer.from(String(token || ''), 'utf8');
  const b = Buffer.from(entry.token, 'utf8');
  if (a.length !== b.length || !crypto.timingSafeEqual(a, b)) return null;

  // Newest socket wins. A seat held by a live socket (second tab, or a drop the server has not
  // noticed yet) rebinds to the newcomer — one socket per seat, always, or private_state would fan
  // out to two devices.
  const previousSocketId = entry.socketId && entry.socketId !== socketId ? entry.socketId : null;

  entry.socketId = socketId;
  entry.connected = true;
  return { playerId, displayName: entry.displayName, token: entry.token, previousSocketId };
}

/**
 * Reclaim a reserved ROOM on a NEW host socket.
 *
 * The host mirror-image of {@link reclaimSeat}, and deliberately the same shape: the token is the
 * authorization, failures are indistinguishable, and the newest socket wins.
 *
 * Returns the roster as well, because the host missed everything that happened while it was away —
 * `player_joined`, `player_left` and `player_rejoined` were all emitted at a socket that no longer
 * existed. Without the roster the host would keep rendering seats as connected that have since
 * dropped, and would never re-send state to a phone that rejoined during the gap.
 *
 * @param {string} code
 * @param {string} token
 * @param {string} socketId  - the new host socket
 * @returns {{ previousSocketId: string|null, players: {playerId: string, displayName: string, connected: boolean}[] }|null}
 */
function reclaimHostSocket(code, token, socketId) {
  const room = rooms.get(code);
  if (!room) return null;

  // Constant-time compare, as for a seat token: a timing difference would leak how much of a
  // guessed token was correct.
  const a = Buffer.from(String(token || ''), 'utf8');
  const b = Buffer.from(room.hostToken, 'utf8');
  if (a.length !== b.length || !crypto.timingSafeEqual(a, b)) return null;

  // Newest socket wins, matching the seat rule. A host socket the server has not yet noticed is
  // dead would otherwise keep receiving the private per-player payloads.
  const previousSocketId =
    room.hostSocketId && room.hostSocketId !== socketId ? room.hostSocketId : null;

  cancelHostReap(room);
  room.hostSocketId = socketId;
  room.hostConnected = true;
  room.hostLeftAt = null;

  return {
    previousSocketId,
    // Public facts only — exactly what `player_joined` already tells the host.
    players: room.players.map(p => ({
      playerId: p.playerId,
      displayName: p.displayName,
      connected: !!p.connected,
    })),
  };
}

/**
 * Arrange for a host-less room to be destroyed once the grace window expires.
 *
 * @param {string} code
 * @param {(code: string, socketIds: string[]) => void} onReap - called with the sockets to notify
 * @param {number} [graceMs]
 */
function scheduleHostReap(code, onReap, graceMs = HOST_GRACE_MS) {
  const room = rooms.get(code);
  if (!room) return;

  cancelHostReap(room);
  const timer = setTimeout(() => {
    const current = rooms.get(code);
    // The host may have come back and dropped again, scheduling a fresh timer; only reap while the
    // room is still host-less.
    if (!current || current.hostConnected) return;
    const socketIds = destroyRoom(code);
    onReap(code, socketIds);
  }, graceMs);

  // Do not hold the process open for a timer that is only a cleanup — it also makes the test
  // runner exit instead of waiting out two minutes of grace window.
  if (typeof timer.unref === 'function') timer.unref();
  room.reapTimer = timer;
}

/** Stop a pending reap (the host came back, or the room is being destroyed now). */
function cancelHostReap(room) {
  if (room && room.reapTimer) {
    clearTimeout(room.reapTimer);
    room.reapTimer = null;
  }
}

/**
 * Destroy a room immediately and return the sockets that were in it.
 * @param {string} code
 * @returns {string[]} player + mirror socket IDs that need telling
 */
function destroyRoom(code) {
  const room = rooms.get(code);
  if (!room) return [];

  cancelHostReap(room);
  const socketIds = [
    ...room.players.filter(p => p.socketId).map(p => p.socketId),
    ...room.mirrors,
  ];
  rooms.delete(code);
  return socketIds;
}

/**
 * Add a mirror display to an existing room.
 * @param {string} code      - Room code
 * @param {string} socketId  - Mirror's socket ID
 * @returns {boolean} True if joined, false if room not found
 */
function joinRoomAsMirror(code, socketId) {
  const room = rooms.get(code);
  if (!room) return false;

  room.mirrors.push(socketId);
  return true;
}

/**
 * Remove a socket from its room. If the socket was the host, destroy the room.
 * @param {string} socketId
 * @returns {{ type: 'host'|'player'|'mirror'|null, code: string|null, playerId: string|null, allSocketIds: string[] }}
 */
function removeSocket(socketId) {
  for (const [code, room] of rooms) {
    // Host disconnect — RESERVE the room, the same way a player disconnect reserves a seat.
    //
    // ⚠ This used to `rooms.delete(code)` and kick every phone and mirror with `room_closed`, which
    // made the host the one participant who could not survive losing its socket. That is backwards:
    // the host holds the ENTIRE game — every tryal card, every hand, the turn order, the phase — so
    // its socket dropping for ten seconds destroyed a game that was still perfectly intact in
    // memory. On Android it is not even an edge case: a notification or a screen lock backgrounds
    // the app and Unity stops pumping the socket.
    //
    // The room now survives with `hostSocketId` null until the host returns with its token, or the
    // grace window expires and the caller reaps it. Players and mirrors are told to WAIT rather
    // than that the room is gone.
    if (room.hostSocketId === socketId) {
      room.hostSocketId = null;
      room.hostConnected = false;
      room.hostLeftAt = Date.now();
      const allSocketIds = [
        ...room.players.filter(p => p.socketId).map(p => p.socketId),
        ...room.mirrors,
      ];
      return { type: 'host', code, playerId: null, allSocketIds };
    }

    // Player disconnect — RESERVE the seat, never delete it.
    //
    // ⚠ This used to splice the entry out, which made reconnection impossible: the seat, its
    // playerId and its identity were gone the instant a phone locked its screen, and the returning
    // player could only come back as a stranger under a fresh id while the host still held their
    // tryals under the old one. The entry now survives with socketId null; the HOST decides what a
    // departure means (free the chair in the lobby, hold it mid-game), because the relay does not
    // know whether a game is running.
    const playerIdx = room.players.findIndex(p => p.socketId === socketId);
    if (playerIdx !== -1) {
      const entry = room.players[playerIdx];
      entry.socketId = null;
      entry.connected = false;
      return { type: 'player', code, playerId: entry.playerId, allSocketIds: [] };
    }

    // Mirror disconnect
    const mirrorIdx = room.mirrors.indexOf(socketId);
    if (mirrorIdx !== -1) {
      room.mirrors.splice(mirrorIdx, 1);
      return { type: 'mirror', code, playerId: null, allSocketIds: [] };
    }
  }

  return { type: null, code: null, playerId: null, allSocketIds: [] };
}

/**
 * Get a room by code.
 * @param {string} code
 * @returns {Room|undefined}
 */
function getRoom(code) {
  return rooms.get(code);
}

/**
 * Find the player entry for a given playerId in a room.
 * @param {string} code
 * @param {string} playerId
 * @returns {PlayerEntry|undefined}
 */
function getPlayerByPlayerId(code, playerId) {
  const room = rooms.get(code);
  if (!room) return undefined;
  return room.players.find(p => p.playerId === playerId);
}

/**
 * Get all socket IDs in a room (host + players + mirrors).
 * @param {string} code
 * @returns {string[]}
 */
function getAllSocketIds(code) {
  const room = rooms.get(code);
  if (!room) return [];
  return [
    // A RESERVED room has no host socket, for the same reason a reserved seat has none.
    ...(room.hostSocketId ? [room.hostSocketId] : []),
    // Reserved seats have no socket — skip them rather than emitting to null.
    ...room.players.filter(p => p.socketId).map(p => p.socketId),
    ...room.mirrors,
  ];
}

/**
 * Get all player socket IDs in a room.
 * @param {string} code
 * @returns {PlayerEntry[]}
 */
function getPlayers(code) {
  const room = rooms.get(code);
  if (!room) return [];
  return room.players;
}

/**
 * Get all mirror socket IDs in a room.
 * @param {string} code
 * @returns {string[]}
 */
function getMirrors(code) {
  const room = rooms.get(code);
  if (!room) return [];
  return room.mirrors;
}

/**
 * Clear all rooms (for testing).
 *
 * Cancels pending reap timers too — a leaked timer would fire against a later test's room.
 */
function clearAll() {
  for (const room of rooms.values()) cancelHostReap(room);
  rooms.clear();
}

module.exports = {
  HOST_GRACE_MS,
  generateRoomCode,
  createRoom,
  joinRoomAsPlayer,
  reclaimSeat,
  reclaimHostSocket,
  scheduleHostReap,
  destroyRoom,
  joinRoomAsMirror,
  removeSocket,
  getRoom,
  getPlayerByPlayerId,
  getAllSocketIds,
  getPlayers,
  getMirrors,
  clearAll,
};
