// The first page at a start's own address. The one-use ticket leaves the address before anything of the work runs, and the app
// says where to go from here.
(async () => {
  const ticket = location.hash.slice(1);
  history.replaceState(null, '', location.pathname);
  const loaded = new Promise((done) => addEventListener('load', done, { once: true }));

  // The worker sends the session along with whatever the work asks for. So a start needs no cookie, which some browsers refuse
  // a frame, and sends none that another work left on the domain. Without it, Ayrport's cookie does.
  const patience = new Promise((done) => setTimeout(done, 3000));
  const worker = (async () => {
    await navigator.serviceWorker.register('worker.js', { scope: '/' });
    return Promise.race([navigator.serviceWorker.ready, patience]);
  })().catch(() => null);
  const takesCookies = () => {
    document.cookie = 'ayrport-asks=1; Path=' + location.pathname +
      (isSecureContext ? '; Secure; SameSite=None; Partitioned' : '');
    return document.cookie.includes('ayrport-asks=1');
  };

  let answer = { ayrport: 'refused', code: 'unavailable' };
  try {
    const reply = await fetch('session', {
      method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ticket })
    });
    const { session, code } = await reply.json();
    if (session) {
      // The one place that belongs to the registration: a store would leave a database behind for every start.
      const told = await worker.then((ready) => ready.navigationPreload.setHeaderValue(session)).then(() => true, () => false);
      answer = told || takesCookies() ? { ayrport: 'open' } : { ayrport: 'refused', code: 'browser-storage' };
    } else answer.code = code ?? answer.code;
  } catch {
    // Without an answer it is unavailable.
  }
  // The frame's own load event comes after this one. Until then the app would take the next page for this one.
  await loaded;
  parent.postMessage(answer, __APP_ORIGIN__);
})();
