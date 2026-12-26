const rocket = document.querySelector('#rocket');
const score = document.querySelector('#score');
const services = window.Ayrport;
const challenge = services?.game.gamelet;
const target = challenge ? 3 : 10;
let live = false;
let launches = 0;
let round = null;
rocket.addEventListener('click', () => {
  if (challenge && !round?.active()) return;
  launches += 1;
  rocket.disabled = launches === target;
  score.textContent = rocket.disabled ? `Mission complete! ${challenge ? 'Three' : 'Ten'} rockets caught.` :
    `Launches: ${launches} / ${target}`;
  if (rocket.disabled) round?.win();
  rocket.style.left = `${10 + Math.random() * 80}%`;
  rocket.style.top = `${15 + Math.random() * 70}%`;
  if (live) void services.multiplayer.broadcast({ kind: 'catch', launches }).catch(showError);
});
function reset() {
  launches = 0;
  score.textContent = `Launches: 0 / ${target}`;
  rocket.disabled = false;
  rocket.style.left = '50%';
  rocket.style.top = '50%';
  rocket.focus();
}

if (challenge) {
  // This is the same rocket, field and scoring, with a shorter target and a local timer.
  for (const element of document.querySelectorAll('.services, .note, #restart')) element.remove();
  document.querySelector('main p').textContent = 'Catch three rockets in 20 seconds.';
  rocket.disabled = true;
  const { playChallenge } = await import('./gamelet.mjs');
  round = playChallenge(window, challenge, reset, paused => { rocket.disabled = paused; });
} else {
  document.querySelector('#restart').addEventListener('click', reset);
  await connect();
}

// Optional platform integration. The game remains playable without Ayrport services.
function showError(error) {
  document.querySelector('#service-status').textContent = `${error.code || 'error'}: ${error.message}`;
}
async function connect() {
  const status = document.querySelector('#service-status');
  const roomInput = document.querySelector('#room');
  const events = document.querySelector('#events');
  let revision = null;
  const requestKey = () => `demo_${Date.now()}_${Math.random().toString(36).slice(2)}`;
  const room = () => ({ roomId: roomInput.value.trim() });
  function log(value) { events.textContent = (JSON.stringify(value) + '\n' + events.textContent).slice(0, 3000); }
  function action(id, callback) {
    document.querySelector(id).addEventListener('click', async event => {
      event.currentTarget.disabled = true;
      try { await callback(); status.textContent = 'Ready.'; } catch (error) { showError(error); }
      finally { document.querySelector(id).disabled = false; }
    });
  }
  action('#save', async () => {
    const result = await services.saves.save({ slot: 'main', data: { launches }, expectedRevision: revision, requestKey: requestKey() });
    revision = result.revision;
  });
  action('#load', async () => {
    const result = await services.saves.load({ slot: 'main' });
    revision = result?.revision ?? null;
    if (result && Number.isInteger(result.data.launches) && result.data.launches >= 0 && result.data.launches <= 10) {
      launches = result.data.launches; score.textContent = `Launches: ${launches} / 10`; rocket.disabled = launches === 10;
    }
  });
  action('#submit-score', async () => { log(await services.scores.submit({ board: 'rockets', score: launches })); });
  action('#leaderboard', async () => { document.querySelector('#scores').textContent = JSON.stringify(await services.scores.leaderboard({ board: 'rockets' }), null, 2); });
  action('#create-room', async () => { const result = await services.multiplayer.create(); roomInput.value = result.roomId; log(result); });
  action('#invite', async () => { log(await services.multiplayer.invite(room())); });
  action('#join-room', async () => { log(await services.multiplayer.join(room())); });
  action('#read-room', async () => { log(await services.multiplayer.read({ ...room(), after: 0 })); });
  action('#send-move', async () => { log(await services.multiplayer.send({ ...room(), requestId: requestKey(), data: { kind: 'turn', launches } })); });
  action('#connect', async () => { log(await services.multiplayer.connect(room())); live = true; });
  action('#leave', async () => { log(await services.multiplayer.leave(room())); live = false; });
  services?.multiplayer.onMessage(log);
  services?.multiplayer.onDisconnect(() => { live = false; status.textContent = 'Live connection ended. Rejoin the room and connect again.'; });
  services?.game.ready(); // playable now: ends Ayrport's loading bar and records the load time
  try {
    const capabilities = await services.capabilities();
    status.textContent = capabilities.canSave ? 'Ayrport connected. Scores are client-reported; saves and rooms belong to this game.' : 'Sign in to Ayrport to use game services.';
    // Opened with a friend's invitation link: straight into their room.
    const invitation = capabilities.canMultiplayer ? await services.multiplayer.invitation() : null;
    if (invitation) { roomInput.value = invitation.roomId; log(await services.multiplayer.join(invitation)); }
  } catch (error) { showError(error); }
  // Keep turn-based membership alive while this demo page is open. Real-time connections also heartbeat.
  setInterval(() => { if (roomInput.value && !live) void services.multiplayer.read(room()).catch(() => {}); }, 20000);
}
