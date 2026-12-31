import { EventAllowance, Rooms, ROOMS } from './rooms';

const room = '0f8fad5b-d9cb-469f-a165-70867728950e';
const sockets: FakeSocket[] = [];

class FakeSocket {
  static readonly OPEN = 1;
  readyState = 1;
  bufferedAmount = 0;
  onopen?: () => void;
  onclose?: () => void;
  onmessage?: (event: { data: string }) => void;
  constructor(readonly url: URL) {
    sockets.push(this);
  }
  send = vi.fn();
  close = vi.fn(() => this.onclose?.());
}

function setup(ask = vi.fn(async () => ({ ticket: 'secret' }) as never)) {
  sockets.length = 0;
  vi.stubGlobal('WebSocket', FakeSocket);
  const emit = vi.fn();
  const invite = vi.fn(() => true);
  const rooms = new Rooms(ask, 'w-1', {
    origin: 'https://app.example',
    emit,
    invite,
    invitation: () => null,
  });
  const request = async (name: string, given = {}) => rooms.additions[ROOMS][name](given);
  return { rooms, ask, emit, invite, request };
}

describe('rooms', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it('takes only what a room needs, and never an address of the work’s own', async () => {
    const { request, ask, invite } = setup();
    for (const name of ['join', 'read', 'send', 'leave', 'connect', 'invite'])
      await expect(request(name, { roomId: '../other' })).rejects.toMatchObject({
        code: 'invalid',
      });
    expect(ask).not.toHaveBeenCalled();
    await request('send', { roomId: room, requestId: 'a', data: { x: 1 }, subject: 'victim' });
    expect(ask).toHaveBeenCalledWith('rooms.send', {
      roomId: room,
      requestId: 'a',
      data: { x: 1 },
    });
    await request('invite', { roomId: room });
    invite.mockReturnValue(false);
    await expect(request('invite', { roomId: room })).rejects.toMatchObject({ code: 'busy' });
    expect(await request('invitation')).toBeNull();
  });

  it('opens a connection with a ticket that the work never sees', async () => {
    const { request, emit, rooms } = setup();
    const connecting = request('connect', { roomId: room });
    await vi.waitFor(() => expect(sockets).toHaveLength(1));
    const [socket] = sockets;
    expect(socket.url.href).toBe(`wss://app.example/api/works/w-1/rooms/${room}/socket`);
    socket.onopen!();
    expect(socket.send).toHaveBeenCalledExactlyOnceWith('secret');
    socket.onmessage!({ data: '{"type":"connected"}' });
    expect(await connecting).toEqual({ roomId: room });

    const message = { type: 'message', roomId: room, data: { x: 1 } };
    socket.onmessage!({ data: JSON.stringify(message) });
    socket.onmessage!({ data: JSON.stringify({ ...message, roomId: 'another' }) });
    expect(emit).toHaveBeenCalledExactlyOnceWith('message', message);
    await request('emit', { data: { y: 2 } });
    expect(socket.send).toHaveBeenLastCalledWith('{"type":"event","data":{"y":2}}');
    await expect(request('emit', { data: { text: 'x'.repeat(2048) } })).rejects.toMatchObject({
      code: 'invalid',
    });
    socket.close();
    expect(emit).toHaveBeenLastCalledWith('disconnected', { roomId: room });
    rooms.close();
  });

  it('opens nothing for a work that was closed meanwhile', async () => {
    let give!: (ticket: never) => void;
    const { request, rooms } = setup(vi.fn(() => new Promise<never>((done) => (give = done))));
    const connecting = request('connect', { roomId: room });
    rooms.close();
    give({ ticket: 'secret' } as never);
    await expect(connecting).rejects.toMatchObject({ code: 'unavailable' });
    expect(sockets).toHaveLength(0);
  });

  it('gives up on a connection that doesn’t open', async () => {
    vi.useFakeTimers();
    const { request, emit } = setup();
    const connecting = request('connect', { roomId: room });
    const refused = expect(connecting).rejects.toMatchObject({ code: 'unavailable' });
    await vi.advanceTimersByTimeAsync(12_000);
    await refused;
    expect(emit).not.toHaveBeenCalled();
  });

  it('lets three seconds of events through at once, then the rate over time', () => {
    vi.useFakeTimers();
    const allowance = new EventAllowance(20);
    const sent = (tries: number) =>
      Array.from({ length: tries }, () => allowance.take()).filter(Boolean).length;
    expect(sent(61)).toBe(60);
    vi.advanceTimersByTime(500);
    expect(sent(11)).toBe(10);
  });
});
