// Before a start: takes away the cookies that works left for each other on their domain. A work has no use for one (RUN-12), and
// Ayrport's own can't be seen from here. The browser keeps this page, so it opens whatever they are.
(async () => {
  const loaded = new Promise((done) => addEventListener('load', done, { once: true }));
  const names = document.cookie.split('; ').map((pair) => pair.slice(0, Math.max(0, pair.indexOf('='))));
  if (document.cookie)
    for (const name of new Set(['', ...names]))
      for (const path of ['/', '/__ayr', '/__ayr/', location.pathname])
        for (const domain of __DOMAINS__)
          for (const kind of ['', '; Secure; SameSite=None', '; Secure; SameSite=None; Partitioned'])
            document.cookie = `${name}=x; Max-Age=0; Path=${path}; Domain=${domain}${kind}`;
  // Chrome takes them away a moment later, and the next page must not send them.
  for (let waits = 0; document.cookie && waits < 50; waits++) await new Promise((done) => setTimeout(done, 20));
  await loaded;
  parent.postMessage({ ayrport: 'clean' }, __APP_ORIGIN__);
})();
