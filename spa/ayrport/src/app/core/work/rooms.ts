import { type Additions, RequestError } from '@jagveerllc/ayrport-player/messages';
import type { Ask } from './account-services';

/**
 * Rooms for a few players, their live events and invitations. The format has none, so they are an addition to it
 * (docs/contracts.md), and only a work that names it in `requires` or `uses` gets it.
 */
export const ROOMS = 'ayrport.org:rooms';
export const ROOM = /^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$/;

/** The server's limits (WorkRooms); BridgeCapabilitiesTests keeps this copy equal. */
export const MULTIPLAYER = {
  durableMessages: true,
  realtime: true,
  maxPlayers: 8,
  messageBytes: 2048,
  eventsPerSecond: 20,
};

/** How long opening a connection may take. */
const PATIENCE = 12_000;

/**
 * The live events one work may send, as the server counts them (`WorkRooms`): `perSecond` over time, and three seconds'
 * worth at once. The server drops what comes above that without a word, so the work hears it here.
 */
export class EventAllowance {
  private left: number;
  private last = performance.now();

  constructor(private readonly perSecond: number) {
    this.left = 3 * perSecond;
  }

  take(): boolean {
    const now = performance.now();
    this.left = Math.min(
      3 * this.perSecond,
      this.left + ((now - this.last) / 1000) * this.perSecond
    );
    this.last = now;
    if (this.left < 1) return false;
    this.left--;
    return true;
  }
}

export interface RoomsHost {
  /** The app's origin, where the socket is. */
  origin: string;
  /** Tells the work: `message` or `disconnected`. */
  emit: (event: string, data: object) => void;
  /** The room of the link that the person came with, or null. */
  invitation: () => string | null;
  /** Shows the person a link into this room. False while the page shows something else. */
  invite: (roomId: string) => boolean;
}

const roomOf = ({ roomId }: Record<string, unknown>): string => {
  if (typeof roomId !== 'string' || !ROOM.test(roomId))
    throw new RequestError('invalid', 'roomId is the ID of a room.');
  return roomId;
};

/** The work's side of the rooms. Credentials and the tickets of connections never reach it. */
export class Rooms {
  private socket: WebSocket | null = null;
  private timer?: ReturnType<typeof setInterval>;
  private generation = 0;
  private active = true;
  private connecting = false;
  private roomId: string | null = null;
  private allowance = new EventAllowance(MULTIPLAYER.eventsPerSecond);

  constructor(
    private readonly ask: Ask,
    private readonly workId: string,
    private readonly host: RoomsHost
  ) {}

  /** The requests that a work can make, by the format's rules for additions. */
  readonly additions: Additions = {
    [ROOMS]: {
      create: () => this.ask('rooms.create'),
      join: (given) => this.ask('rooms.join', { roomId: roomOf(given) }),
      read: (given) =>
        this.ask('rooms.read', {
          roomId: roomOf(given),
          ...(given['after'] !== undefined && { after: given['after'] }),
        }),
      send: (given) =>
        this.ask('rooms.send', {
          roomId: roomOf(given),
          requestId: given['requestId'],
          data: given['data'],
        }),
      leave: async (given) => {
        const roomId = roomOf(given);
        const left = await this.ask('rooms.leave', { roomId });
        if (roomId === this.roomId) this.disconnect();
        return left;
      },
      connect: (given) => this.connect(roomOf(given)),
      emit: (given) => this.send(given['data']),
      disconnect: () => {
        this.disconnect();
        return null;
      },
      invitation: () => {
        const roomId = this.host.invitation();
        return roomId ? { roomId } : null;
      },
      invite: (given) => {
        if (!this.host.invite(roomOf(given)))
          throw new RequestError('busy', 'The player has something else open.');
        return null;
      },
    },
  };

  close(): void {
    this.active = false;
    this.disconnect();
  }

  private send(data: unknown): null {
    if (
      !data ||
      typeof data !== 'object' ||
      Array.isArray(data) ||
      new TextEncoder().encode(JSON.stringify(data)).length > MULTIPLAYER.messageBytes
    )
      throw new RequestError('invalid', 'data is an object of at most 2 KiB of JSON.');
    const { socket } = this;
    if (!socket || socket.readyState !== WebSocket.OPEN || socket.bufferedAmount > 65536)
      throw new RequestError('unavailable', 'There is no live connection.');
    if (!this.allowance.take())
      throw new RequestError(
        'busy',
        `Send at most ${MULTIPLAYER.eventsPerSecond} live events a second.`
      );
    socket.send(JSON.stringify({ type: 'event', data }));
    return null;
  }

  private async connect(roomId: string): Promise<{ roomId: string }> {
    if (this.connecting) throw new RequestError('busy', 'A connection is already opening.');
    this.disconnect();
    this.connecting = true;
    const generation = this.generation;
    const until = Date.now() + PATIENCE;
    try {
      const { ticket } = await this.ask<{ ticket: string }>('rooms.ticket', { roomId });
      if (!this.active || generation !== this.generation)
        throw new RequestError('unavailable', 'The work was closed.');
      await this.open(roomId, ticket, generation, until - Date.now());
      return { roomId };
    } finally {
      this.connecting = false;
    }
  }

  private open(
    roomId: string,
    ticket: string,
    generation: number,
    patience: number
  ): Promise<void> {
    const url = new URL(
      `/api/works/${encodeURIComponent(this.workId)}/rooms/${encodeURIComponent(roomId)}/socket`,
      this.host.origin
    );
    url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(url);
    this.socket = socket;
    this.roomId = roomId;
    this.allowance = new EventAllowance(MULTIPLAYER.eventsPerSecond);
    const isCurrent = () => this.active && generation === this.generation;
    return new Promise<void>((resolve, reject) => {
      let ready = false;
      const fail = () => reject(new RequestError('unavailable', 'The connection didn’t open.'));
      const timer = setTimeout(() => {
        socket.close();
        fail();
      }, patience);
      socket.onopen = () => socket.send(ticket);
      socket.onmessage = ({ data }) => {
        if (!isCurrent() || typeof data !== 'string' || data.length > 16384) return;
        let message;
        try {
          message = JSON.parse(data);
        } catch {
          return;
        }
        if (message.type === 'connected' && !ready) {
          ready = true;
          clearTimeout(timer);
          this.timer = setInterval(() => {
            if (socket.readyState === WebSocket.OPEN) socket.send('{"type":"ping"}');
          }, 20_000);
          resolve();
        } else if (ready && message.type === 'message' && message.roomId === roomId)
          this.host.emit('message', message);
      };
      socket.onerror = () => {
        clearTimeout(timer);
        socket.close();
        fail();
      };
      socket.onclose = () => {
        clearTimeout(timer);
        if (isCurrent()) {
          clearInterval(this.timer);
          this.socket = null;
          this.roomId = null;
          // A connection that never opened is reported by the refused request alone.
          if (ready) this.host.emit('disconnected', { roomId });
        }
        if (!ready) fail();
      };
    });
  }

  private disconnect(): void {
    this.generation++;
    clearInterval(this.timer);
    this.socket?.close();
    this.socket = null;
    this.roomId = null;
  }
}
