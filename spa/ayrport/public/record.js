// The opener and fragment identify a single editor session. Never ask for
// permission on load, in an iframe or in response to a message.
'use strict';
const nonce = location.hash.slice(1);
history.replaceState(null, '', location.pathname);
const statusLine = document.querySelector('#status');
const start = document.querySelector('#start');
const stopButton = document.querySelector('#stop');
const send = document.querySelector('#send');
const preview = document.querySelector('audio');
let recorder, stream, timer, take;
let closedByUser = false;

function connected() {
  try {
    return (
      window.isSecureContext &&
      window.top === window &&
      /^[0-9a-f-]{36}$/.test(nonce) &&
      window.opener &&
      !window.opener.closed &&
      window.opener.origin === location.origin
    );
  } catch {
    return false;
  }
}

function stop() {
  clearInterval(timer);
  if (recorder?.state === 'recording') recorder.stop();
  stream?.getTracks().forEach((track) => track.stop());
  stream = undefined;
  stopButton.hidden = true;
}

function discard() {
  recorder = undefined;
  stop();
  take = undefined;
  send.hidden = preview.hidden = true;
  if (preview.src) {
    preview.pause();
    URL.revokeObjectURL(preview.src);
    preview.removeAttribute('src');
  }
}

function cancel() {
  closedByUser = true;
  discard();
  window.close();
}

function failed(message) {
  discard();
  start.disabled = false;
  statusLine.textContent = message + ' Try again or close this window and import a file.';
}

document.querySelector('#cancel').onclick = cancel;
window.addEventListener('pagehide', () => {
  closedByUser = true;
  discard();
});
stopButton.onclick = stop;
send.onclick = () => {
  if (closedByUser || !take || !connected()) return cancel();
  send.disabled = true;
  window.opener.postMessage({ nonce, file: take }, location.origin);
};

if (connected()) {
  setInterval(() => {
    if (!connected()) cancel();
  }, 500);
  if (window.MediaRecorder && navigator.mediaDevices?.getUserMedia) {
    start.disabled = false;
    statusLine.textContent = 'Microphone off';
  } else {
    statusLine.textContent = 'Recording is unavailable. Close this window and import a file.';
  }
}

start.onclick = async (event) => {
  if (!event.isTrusted || start.disabled || closedByUser || !connected()) return;
  discard();
  start.disabled = true;
  statusLine.textContent = 'Waiting for microphone permission…';
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
    if (closedByUser || !connected()) return cancel();
    const session = (recorder = new MediaRecorder(stream));
    const clips = [];
    let bytes = 0;
    session.ondataavailable = ({ data }) => {
      if (recorder !== session || !data.size) return;
      bytes += data.size;
      if (bytes > 96 * 1024 ** 2) return failed('This recording exceeds 96 MiB.');
      clips.push(data);
    };
    session.onerror = () => {
      if (recorder === session) failed('Recording failed.');
    };
    session.onstop = () => {
      if (recorder !== session) return;
      stop();
      if (!clips.length) return failed('Nothing was recorded.');
      const type = clips[0].type || session.mimeType;
      const extension = type.split(';')[0].split('/')[1];
      take = new File(clips, 'take.' + extension, { type });
      preview.src = URL.createObjectURL(take);
      preview.hidden = send.hidden = false;
      statusLine.textContent = 'Microphone off. Listen before using this take.';
      start.textContent = 'Discard and record again';
      start.disabled = false;
    };
    session.start(1000);
    stopButton.hidden = false;
    stopButton.focus();
    const began = performance.now();
    statusLine.textContent = 'Recording…';
    timer = setInterval(() => {
      const elapsed = Math.floor((performance.now() - began) / 1000);
      statusLine.textContent = 'Recording · ' + elapsed + ' s';
      if (elapsed >= 900) stop();
    }, 1000);
  } catch (error) {
    failed(
      error.name === 'NotAllowedError'
        ? 'Microphone permission was denied.'
        : 'Microphone unavailable.'
    );
  }
};
