// Loads what most works start with, their engine, before anybody opens one. It is a page on the works' domain, because
// browsers keep apart what different sites load: the app's own copy would be of no use to a work.
(async () => {
  let ayrport = 'ahead';
  try {
    await Promise.all(__LIBRARIES__.map(async (address) => {
      const reply = await fetch(address, { credentials: 'omit', priority: 'low' });
      if (!reply.ok) throw new Error('Unavailable');
      // The browser keeps only what was read to the end. Nothing here needs the content.
      await reply.body.pipeTo(new WritableStream());
    }));
  } catch {
    ayrport = 'refused'; // A work loads for itself what is missing.
  }
  parent.postMessage({ ayrport }, __APP_ORIGIN__);
})();
