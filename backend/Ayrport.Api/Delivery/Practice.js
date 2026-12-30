// Executed on the practice origin, with no SDK, network, application router or user scripts.
(() => {
  "use strict";
  const { host, kit } = document.body.dataset;
  const nonce = location.hash.slice(1);
  if (parent === window || !/^[a-f0-9-]{36}$/.test(nonce)) return;
  const type = "ayrport.practice.v1";
  const send = (event, payload) =>
    parent.postMessage({ type, nonce, event, payload }, host);
  const canvas = document.querySelector("canvas");
  let session,
    finished = false,
    state = null;
  const dispose = () => {
    removeEventListener("message", receive);
    session?.dispose();
    session = state = null;
  };
  function receive(e) {
    const message = e.data;
    if (
      e.source !== parent ||
      e.origin !== host ||
      message?.type !== type ||
      message.nonce !== nonce
    )
      return;
    const { event, payload } = message;
    try {
      if (event === "dispose") return dispose();
      if (event === "start" && !session) {
        const { project, level, spawn, challenge, detail } = payload;
        if (
          project?.kit !== kit ||
          project.format !== "game/project.v1" ||
          JSON.stringify(payload).length > 512 * 1024 ||
          typeof challenge !== "boolean" ||
          (detail != null && detail !== "high" && detail !== "low") ||
          (level != null && typeof level !== "string") ||
          (spawn && (!Number.isInteger(spawn.x) || !Number.isInteger(spawn.y)))
        )
          throw Error();
        session = globalThis.startKit(canvas, project, {
          level,
          spawn,
          challenge,
          detail,
          muted: true,
          reducedMotion: matchMedia("(prefers-reduced-motion: reduce)").matches,
          onSave(data) {
            if (!challenge && JSON.stringify(data).length <= 8192)
              state = structuredClone(data);
          },
          onFinish(result) {
            if (finished || !session) return;
            finished = true;
            send("finished", {
              won: result.won === true,
              score: Number.isFinite(result.score) ? result.score : 0,
            });
          },
        });
        send("playing");
      } else if (event === "pause" && typeof payload === "boolean")
        session?.pause(payload);
      else if (event === "mute" && typeof payload === "boolean")
        session?.mute(payload);
      else if (event === "restart" && session) {
        finished = false;
        state = null;
        session.restart();
        send("restarted");
        canvas.focus();
      }
    } catch {
      send("error");
      dispose();
    }
  }
  addEventListener("message", receive);
  addEventListener("pagehide", dispose, { once: true });
  addEventListener(
    "error",
    () => {
      send("error");
      dispose();
    },
    { once: true },
  );
  send("ready");
})();
