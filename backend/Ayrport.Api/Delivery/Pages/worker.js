// Ayrport's worker at a start's own address: it sends the session along with what the work asks for, and nothing else. It is the
// only one that the address allows.
const safari = /AppleWebKit/.test(navigator.userAgent) && !/Chrome\//.test(navigator.userAgent);
let session;
const find = async () => {
  const { headerValue } = await registration.navigationPreload.getState();
  return headerValue === 'true' ? undefined : headerValue; // What it is before anybody sets it.
};

addEventListener('install', () => skipWaiting());
addEventListener('fetch', (event) => {
  const { request } = event;
  const { origin, pathname } = new URL(request.url);
  if (origin !== location.origin || pathname.startsWith('/__ayr/') || !['GET', 'HEAD'].includes(request.method)) return;
  // A page outside of the frame and a worker that outlives it are for the server to refuse.
  if (['document', 'sharedworker'].includes(request.destination)) return;
  event.respondWith(answer(request));
});

async function answer(request) {
  const { url, method, mode, destination, signal } = request;
  const headers = new Headers(request.headers);
  session ??= await find();
  if (session) headers.set('Ayrport-Session', session);
  // Only these may have an answer from another address, which the engine files have.
  const anywhere = ['cors', 'no-cors'].includes(mode) && ['', 'script'].includes(destination);
  const reply = await fetch(url, {
    method, headers, signal, mode: anywhere ? 'cors' : 'same-origin', credentials: session ? 'omit' : 'same-origin'
  });
  // An engine file, which the browser should have already. Chrome and Firefox keep apart what a page and its worker load, so the
  // page goes on to it. Safari doesn't, and would load anew what a worker leads to.
  const at = reply.headers.get('Ayrport-At');
  if (!at) return reply;
  return safari ? fetch(at, { signal, credentials: 'omit' }) : Response.redirect(at);
}
