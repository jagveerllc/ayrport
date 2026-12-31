// The panel under the game: the scoreboard, which every player of the format can have, and rooms, which only Ayrport has.
const ROOMS = 'ayrport.org:rooms';

const find = (selector) => document.querySelector(selector);

export function services(player, progress) {
  const status = find('#service-status');
  const input = find('#room');
  let live = false;

  const say = (text) => (status.textContent = text);
  const fail = (error) => say(`${error.code ?? 'error'}: ${error.message}`);
  const log = (value) => {
    const events = find('#events');
    events.textContent = `${JSON.stringify(value)}\n${events.textContent}`.slice(0, 3000);
  };
  function action(selector, act) {
    const button = find(selector);
    button.addEventListener('click', async () => {
      button.disabled = true;
      await act().then((text) => say(text ?? 'Done.'), fail);
      button.disabled = false;
    });
  }

  action('#submit-score', async () => {
    await player.scores.submit('rockets', progress.total);
    return `Your score: ${progress.total}`;
  });
  action('#leaderboard', async () => {
    const top = await player.scores.top('rockets');
    find('#scores').textContent = JSON.stringify(top, null, 2);
  });

  const ask = (what, given) => player.request(`${ROOMS}.${what}`, given);
  const room = () => ({ roomId: input.value.trim() });
  const join = async (invited) => {
    input.value = invited.roomId;
    log(await ask('join', invited));
  };
  action('#create-room', async () => {
    const made = await ask('create');
    input.value = made.roomId;
    log(made);
  });
  action('#invite', async () => log(await ask('invite', room())));
  action('#join-room', () => join(room()));
  action('#read-room', async () => log(await ask('read', { ...room(), after: 0 })));
  action('#send-move', async () => {
    const data = { kind: 'turn', caught: progress.caught };
    log(await ask('send', { ...room(), requestId: crypto.randomUUID(), data }));
  });
  action('#connect', async () => {
    log(await ask('connect', room()));
    live = true;
  });
  action('#leave', async () => {
    log(await ask('leave', room()));
    live = false;
  });
  player.on(`${ROOMS}.message`, log);
  player.on(`${ROOMS}.disconnected`, () => {
    live = false;
    say('The live connection ended. Join the room and connect again.');
  });
  // Somebody who does nothing for a minute is no longer in the room.
  setInterval(() => {
    if (input.value && !live) ask('read', { ...room(), after: 0 }).catch(() => {});
  }, 20_000);

  return {
    say,
    fail,
    /** Everybody who is connected to the room hears of each rocket. */
    caught({ caught }) {
      if (live) ask('emit', { data: { kind: 'catch', caught } }).catch(fail);
    },
    async ready() {
      say(player.has('saves') ? 'Your progress is saved.' : 'Nothing is saved here.');
      find('#rooms').hidden = !player.has(ROOMS);
      if (!player.has(ROOMS)) return;
      // Who came with a friend's link is taken into their room.
      const invited = await ask('invitation').catch(() => null);
      if (invited) await join(invited).then(() => say('You are in the room.'), fail);
    },
  };
}
