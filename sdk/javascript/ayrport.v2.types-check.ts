// Compiled (never run) by `tsc -p sdk/javascript`: the declarations describe the SDK as games use it. The lines
// marked as expected errors are mistakes the types must catch.

async function typedGame(): Promise<void> {
  const gamelet: string | null = Ayrport.game.gamelet;
  if (gamelet) return;
  Ayrport.game.loadingProgress(0.5);
  const sent: boolean = Ayrport.game.ready();
  void sent;
  // @ts-expect-error Progress is a fraction.
  Ayrport.game.loadingProgress('50%');
  const capabilities: Ayrport.Capabilities = await Ayrport.capabilities();
  if (!capabilities.canSave) return;
  const { playerId, name } = await window.Ayrport.player();
  playerId.toUpperCase();
  // @ts-expect-error Players may be anonymous.
  name.toUpperCase();

  interface Progress { [key: string]: Ayrport.Json; level: number; name: string }
  const saved = await Ayrport.saves.load<Progress>({ slot: 'main' });
  const level: number = saved?.data.level ?? 1;
  const written = await Ayrport.saves.save<Progress>({
    slot: 'main', data: { level: level + 1, name: 'x' }, expectedRevision: saved?.revision ?? null,
    requestKey: 'k',
  });
  written.revision.trim();
  for (const slot of await Ayrport.saves.list()) slot.updatedAt.trim();
  await Ayrport.saves.delete({ slot: 'main', expectedRevision: written.revision });
  // @ts-expect-error A delete needs the revision it replaces.
  await Ayrport.saves.delete({ slot: 'main' });
  // @ts-expect-error A save says what it replaces, null for a new slot.
  await Ayrport.saves.save({ slot: 'main', data: {} });
  // @ts-expect-error Save data is JSON.
  await Ayrport.saves.save({ slot: 'main', data: { at: new Date() }, expectedRevision: null });

  const preferences = await Ayrport.preferences.update({ patch: { volume: 0.5, muted: null, theme: 'dark' } });
  const volume = preferences.data['volume'];
  if (typeof volume === 'number') volume.toFixed(1);
  // @ts-expect-error Preferences are flat.
  await Ayrport.preferences.update({ patch: { audio: { volume: 1 } } });

  const best = await Ayrport.scores.submit({ board: 'highscores', score: 10 });
  best.score.toFixed();
  const mine = await Ayrport.scores.mine({ board: 'highscores' });
  if (mine.score !== null) mine.score.toFixed();
  const board = await Ayrport.scores.leaderboard({ board: 'highscores' });
  board.entries.map((entry) => `${entry.rank}. ${entry.name ?? 'Anonymous'} ${Ayrport.scores.format(entry.score, board)}`);
  const ascending: boolean = board.order === 'ascending';
  void ascending;
  if (best.improved && mine.score !== null && 'rank' in mine) mine.rank.toFixed();
  Ayrport.scores.format(83456, { format: 'time', decimals: 0 });
  // @ts-expect-error Formats are integer, time or decimal.
  Ayrport.scores.format(1, { format: 'percent', decimals: 0 });
  // @ts-expect-error A score needs a board.
  await Ayrport.scores.submit({ score: 1 });

  const unlock = await Ayrport.achievements.unlock('first_win');
  if (unlock.newlyUnlocked) unlock.name.toUpperCase();
  const achievements = await Ayrport.achievements.list();
  achievements.achievements.filter((a) => a.unlocked && !a.hidden).map((a) => a.description ?? a.name);
  `${achievements.unlocked}/${achievements.total}`;
  // @ts-expect-error An achievement is unlocked by its id.
  await Ayrport.achievements.unlock({ id: 'first_win' });

  const invitation = await Ayrport.multiplayer.invitation();
  if (invitation) await Ayrport.multiplayer.join(invitation);
  const room = await Ayrport.multiplayer.create();
  await Ayrport.multiplayer.invite({ roomId: room.roomId });
  const read = await Ayrport.multiplayer.read({ roomId: room.roomId, after: room.cursor });
  if (read.resetRequired) read.messages.forEach((message) => message.data);
  await Ayrport.multiplayer.send({ roomId: room.roomId, requestId: 'r1', data: { move: 4 } });
  const off = Ayrport.multiplayer.onMessage(({ playerId: sender, data }) => [sender, data]);
  Ayrport.multiplayer.onDisconnect(({ roomId }) => roomId);
  off();
  await Ayrport.multiplayer.connect({ roomId: room.roomId });
  await Ayrport.multiplayer.broadcast({ x: 1 });
  // @ts-expect-error Live events are objects.
  await Ayrport.multiplayer.broadcast('x');
  await Ayrport.multiplayer.leave({ roomId: room.roomId });

  try {
    await Ayrport.player();
  } catch (error) {
    const code: Ayrport.ErrorCode = (error as Ayrport.AyrportError).code;
    if (code === 'sign-in-required' || code === 'some-future-code') return;
  }
  const mirror = await Ayrport.storage.mirror({
    keys: (key) => key.startsWith('save.'),
    onError: (error) => error.code,
  });
  const restored: number = mirror.mirrored ? mirror.restored : 0;
  if (!mirror.mirrored && mirror.reason === 'no-cloud-saves') void restored;
  await Ayrport.storage.mirror({ keys: 'save.', slot: 'local' });
  // @ts-expect-error Keys are a prefix or a filter.
  await Ayrport.storage.mirror({ keys: ['a'] });
  const flushed: boolean = await Ayrport.storage.flush();
  Ayrport.storage.stop();
  void flushed;
  const configured: boolean = Ayrport.configure('https://app.example.com', 'nonce');
  // @ts-expect-error The SDK object is read-only.
  Ayrport.saves = Ayrport.saves;
  void configured;
}

void typedGame;
