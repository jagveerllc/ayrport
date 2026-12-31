// The SDK of the Ayrport format, @jagveerllc/ayrport-sdk. Apache-2.0, https://github.com/jagveerllc/ayr. A copy, never edited here.
// dist/forms.js
var VERSIONS = [1];
var MOST = {
  /** Requests that are open at once. */
  open: 32,
  /** Bytes of JSON in a message. */
  message: 12e5,
  /** Bytes of JSON in a save. */
  save: 2 ** 20,
  /** How deep the data of a save is nested. */
  depth: 60,
  settings: 32,
  /** Bytes of JSON of all settings together. */
  settingsBytes: 4096,
  /** Bytes of JSON in the details of `finished`. */
  details: 4096,
  score: 1e12,
  /** Entries in the list of the best scores. */
  entries: 50
};
var RequestError = class extends Error {
  code;
  name = "RequestError";
  constructor(code, message) {
    super(message);
    this.code = code;
  }
};
var refuse = (code, message) => {
  throw new RequestError(code, message);
};
var isObject = (value) => typeof value === "object" && value !== null && !Array.isArray(value);
var bytesOf = (text) => new TextEncoder().encode(text).length;
var isWhole = (text) => !/\p{Surrogate}/u.test(text);
function isJson(value, depth = MOST.depth) {
  if (typeof value === "string")
    return isWhole(value);
  if (typeof value === "number")
    return Number.isFinite(value);
  if (typeof value !== "object")
    return typeof value === "boolean";
  if (value === null)
    return true;
  if (depth === 0)
    return false;
  if (Array.isArray(value))
    return Array.from(value).every((part) => isJson(part, depth - 1));
  return Object.prototype.toString.call(value) === "[object Object]" && Object.entries(value).every(([name, part]) => isWhole(name) && isJson(part, depth - 1));
}
function isSame(one, other) {
  if (typeof one !== "object" || typeof other !== "object" || !one || !other)
    return one === other;
  const names = Object.keys(one);
  return Array.isArray(one) === Array.isArray(other) && names.length === Object.keys(other).length && names.every((name) => Object.hasOwn(other, name) && isSame(one[name], other[name]));
}
function inTurn() {
  let last = Promise.resolve();
  return (job) => {
    const mine = last.then(job);
    last = mine.catch(() => {
    });
    return mine;
  };
}

// dist/answers.js
function failed(error) {
  console.error(error);
  return { error: { code: "failed", message: "Something went wrong. Try again." } };
}
var slotOf = ({ slot }) => typeof slot === "string" && /^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$/.test(slot) ? slot : refuse("invalid", "slot has 1 to 64 letters, digits, _ or -, and begins with a letter or a digit.");
var revisionOf = ({ revision }) => revision === null || Number.isSafeInteger(revision) && revision >= 1 ? revision : refuse("invalid", "revision is a whole number from 1 on, or null for an empty slot.");
function dataOf({ data }) {
  if (!isJson(data))
    refuse("invalid", `data is JSON, nested up to ${MOST.depth} deep.`);
  if (bytesOf(JSON.stringify(data)) > MOST.save)
    refuse("too-large", "A save has at most 1 MiB of JSON.");
  return data;
}
function changesOf({ changes }) {
  if (!isObject(changes))
    return refuse("invalid", "changes is an object.");
  for (const [key, value] of Object.entries(changes)) {
    if (!/^[A-Za-z][A-Za-z0-9_-]{0,31}$/.test(key))
      refuse("invalid", `A setting can't have the name ${key.slice(0, 40)}. A name has up to 32 letters, digits, _ or -, and begins with a letter.`);
    const right = value === null || typeof value !== "object" && isJson(value) && // Characters, not halves of them. No character has more than two.
    (typeof value !== "string" || value.length <= 256 && [...value].length <= 128);
    if (!right)
      refuse("invalid", `${key} can't have this value. A setting is true, false, a number or a text of up to 128 characters.`);
  }
  return changes;
}
var named = (all, id, kind) => typeof id !== "string" ? refuse("invalid", `The name of the ${kind} is a text.`) : all?.find((one) => one.id === id) ?? refuse("not-found", `There is no ${kind} ${id.slice(0, 80)} in ayr.json.`);
function createAnswers(services, { lists = {}, additions = {}, preview = false } = {}) {
  const has = (name) => !preview && services[name] || refuse("unavailable", preview ? "Progress is closed in a preview." : `This player has no ${name} for this work.`);
  const boardOf = ({ board }) => named(lists.boards, board, "board");
  const requests = /* @__PURE__ */ new Map([
    ["saves.list", async () => ({ saves: await has("saves").list() })],
    ["saves.load", (given) => has("saves").load(slotOf(given))],
    ["saves.save", (given) => has("saves").save(slotOf(given), dataOf(given), revisionOf(given))],
    [
      "saves.delete",
      async (given) => {
        await has("saves").delete(slotOf(given), revisionOf(given));
        return null;
      }
    ],
    ["settings.load", async () => ({ settings: await has("settings").load() })],
    [
      "settings.update",
      async (given) => ({ settings: await has("settings").update(changesOf(given)) })
    ],
    [
      "scores.submit",
      (given) => {
        const scores = has("scores");
        const board = boardOf(given);
        const score = given["score"];
        if (!Number.isInteger(score) || Math.abs(score) > MOST.score)
          refuse("invalid", "score is a whole number from -10^12 to 10^12.");
        return scores.submit(board, score);
      }
    ],
    ["scores.mine", (given) => has("scores").mine(boardOf(given))],
    [
      "scores.top",
      async (given) => ({
        entries: (await has("scores").top(boardOf(given))).slice(0, MOST.entries)
      })
    ],
    [
      "achievements.unlock",
      async (given) => {
        const achievements = has("achievements");
        const { id } = named(lists.achievements, given["id"], "achievement");
        return { id, ...await achievements.unlock(id) };
      }
    ],
    [
      "achievements.list",
      async () => {
        const unlocked = await has("achievements").list();
        const timeOf = (id) => unlocked.find((one) => one.id === id)?.unlockedAt ?? null;
        return {
          achievements: (lists.achievements ?? []).map(({ id }) => ({
            id,
            unlockedAt: timeOf(id)
          }))
        };
      }
    ],
    ["person.get", () => has("person").get()]
  ]);
  for (const [name, added] of Object.entries(additions))
    for (const [request, run] of Object.entries(added))
      requests.set(`${name}.${request}`, (given) => preview ? refuse("unavailable", "This is closed in a preview.") : run(given));
  return {
    /** The services that answer now, for the welcome. */
    names: preview ? [] : [...Object.keys(services), ...Object.keys(additions)],
    async answer(request, given = {}) {
      try {
        const run = requests.get(request);
        if (!run)
          return refuse("unsupported", `This player doesn't know ${request.slice(0, 80)}.`);
        if (!isObject(given))
          return refuse("invalid", "with is an object.");
        return { result: await run(given) };
      } catch (error) {
        if (error instanceof RequestError)
          return { error: { code: error.code, message: error.message } };
        return failed(error);
      }
    }
  };
}

// dist/keeping.js
var MOST_SAVES = 50;
function keepSaves(shelf, savedBy, now = () => (/* @__PURE__ */ new Date()).toISOString()) {
  const about = (slot, { revision, savedAt, savedBy: savedBy2 }) => ({
    slot,
    revision,
    savedAt,
    savedBy: savedBy2
  });
  const kept = async (values, slot) => await values.get(`save/${slot}`);
  return {
    list: () => shelf.use(async (values) => {
      const all = [];
      for (const name of await values.names("save/")) {
        const slot = name.slice("save/".length);
        all.push(about(slot, await kept(values, slot)));
      }
      return all;
    }),
    load: (slot) => shelf.use(async (values) => {
      const save = await kept(values, slot);
      return save ? { ...about(slot, save), data: await values.get(`data/${slot}`) } : null;
    }),
    save: (slot, data, revision) => shelf.use(async (values) => {
      const stored = await kept(values, slot);
      if (stored?.sent === revision && isSame(data, await values.get(`data/${slot}`)))
        return about(slot, stored);
      if (revision !== (stored?.revision ?? null))
        refuse("conflict", "There is another save in this slot. Load it first.");
      if (!stored && (await values.names("save/")).length >= MOST_SAVES)
        refuse("full", "There is no room for another save.");
      const next = (await values.get("revision") ?? 0) + 1;
      const save = { revision: next, savedAt: now(), savedBy, sent: revision };
      values.set("revision", next);
      values.set(`save/${slot}`, save);
      values.set(`data/${slot}`, data);
      return about(slot, save);
    }),
    delete: (slot, revision) => shelf.use(async (values) => {
      const stored = await kept(values, slot);
      if (stored && revision !== stored.revision)
        refuse("conflict", "There is another save in this slot. Load it first.");
      values.delete(`save/${slot}`);
      values.delete(`data/${slot}`);
    })
  };
}
function keepSettings(shelf) {
  const stored = async (values) => await values.get("settings") ?? {};
  return {
    load: () => shelf.use(stored),
    update: (changes) => shelf.use(async (values) => {
      const settings = { ...await stored(values) };
      for (const [key, value] of Object.entries(changes))
        if (value === null)
          delete settings[key];
        else
          settings[key] = value;
      if (Object.keys(settings).length > MOST.settings || bytesOf(JSON.stringify(settings)) > MOST.settingsBytes)
        refuse("too-large", "A work has at most 32 settings with 4 KiB of JSON.");
      values.set("settings", settings);
      return settings;
    })
  };
}
function shelfOn(map) {
  const run = inTurn();
  return {
    use: (job) => run(async () => {
      const changes = /* @__PURE__ */ new Map();
      const get = (name) => changes.has(name) ? changes.get(name) : map.get(name);
      const result = await job({
        get,
        names: (start) => [.../* @__PURE__ */ new Set([...map.names(), ...changes.keys()])].filter((name) => name.startsWith(start) && get(name) !== void 0),
        set: (name, value) => changes.set(name, value),
        delete: (name) => changes.set(name, void 0)
      });
      map.write(changes);
      return result;
    })
  };
}

// dist/index.js
var PATIENCE = 2e3;
var LONGEST_STEP = 0.1;
var MOST_ERRORS = 10;
var MOST_SAID = 100;
var GESTURES = ["pointerup", "keydown", "click"];
var REFUSED = [
  "unsupported",
  "unavailable",
  "invalid",
  "not-found",
  "conflict",
  "too-large",
  "full",
  "busy"
];
var SILENT = ["NotAllowedError", "AbortError"];
var connection;
function connect(options = {}) {
  return connection ??= new Promise((done) => {
    const player = new Player(options);
    const { parent } = window;
    if (parent === window)
      return done(player);
    const listen = ({ source, data, ports }) => {
      if (source !== parent || !isObject(data) || data["ayr"] !== "welcome")
        return;
      removeEventListener("message", listen);
      take(player, data, ports[0]);
      done(player);
    };
    addEventListener("message", listen);
    parent.postMessage({ ayr: "hello", versions: VERSIONS }, "*");
    setTimeout(done, PATIENCE, player);
  });
}
var take;
var Player = class {
  static {
    take = (player, welcome, port) => player.#take(welcome, port);
  }
  /** What the player said when it answered the greeting, or `null` without a player. */
  welcome = null;
  #paused = false;
  #sound = true;
  #send;
  /** What answers without a player. */
  #own;
  #port = null;
  /** Requests without an answer, and those that wait because so many are open. */
  #open = /* @__PURE__ */ new Map();
  #later = [];
  #lastId = 0;
  #said = [];
  #loaded = -1;
  #listeners = /* @__PURE__ */ new Map();
  #followers = /* @__PURE__ */ new Set();
  /** Everything that a work asked for and that isn't done. */
  #running = /* @__PURE__ */ new Set();
  /** For each slot, the revision that the work knows. */
  #revisions = /* @__PURE__ */ new Map();
  /** For each slot, the change that ended without a clear answer. */
  #unclear = /* @__PURE__ */ new Map();
  #turns = /* @__PURE__ */ new Map();
  #waiting = /* @__PURE__ */ new Map();
  constructor({ preview, backgroundSound = false }) {
    const { names, send } = alone(Boolean(preview));
    this.#own = names;
    this.#send = send;
    this.#watchErrors();
    const goesOn = backgroundSound && !preview;
    document.addEventListener("visibilitychange", () => {
      if (!this.welcome && !goesOn)
        this.#hear(document.hidden ? "pause" : "resume", {});
    });
    addEventListener("pagehide", () => {
      if (!this.welcome)
        this.#hear("closing", {});
    });
    this.#paused = document.hidden && !goesOn;
    this.#watchGestures();
  }
  // --- What the player says ---
  /** Whether the person can't see or reach the work now. */
  get paused() {
    return this.#paused;
  }
  /** Whether the person wants sound. */
  get sound() {
    return this.#sound;
  }
  /** What the person reads, by BCP 47, such as `en-GB`. */
  get language() {
    return this.welcome?.language ?? navigator.language;
  }
  /** Whether the person wants less motion. */
  get reducedMotion() {
    return this.welcome?.reducedMotion || matchMedia("(prefers-reduced-motion: reduce)").matches;
  }
  /** The ID of the chapter to start at, or `null`. */
  get chapter() {
    return this.welcome?.chapter ?? null;
  }
  /** Whether a service answers now, such as `saves`. In a preview none does. */
  has(service) {
    return (this.welcome?.services ?? this.#own).includes(service);
  }
  /**
   * Calls `listener` at once and whenever something in the state changes: when to stop, and when to be silent. Also with
   * the first click, tap or key, because a browser allows no sound before it: start all that sounds here. Gives a function
   * that ends it.
   */
  follow(listener) {
    this.#followers.add(listener);
    this.#tell(listener);
    return () => this.#followers.delete(listener);
  }
  /**
   * Calls `step` for every picture that the browser draws, with the seconds since the last one, and not while the work is
   * paused. Gives a function that ends it.
   */
  animate(step) {
    let last = null;
    let next = 0;
    let running = false;
    const draw = (now) => {
      next = requestAnimationFrame(draw);
      const seconds = last === null ? 0 : Math.min((now - last) / 1e3, LONGEST_STEP);
      last = now;
      step(seconds);
    };
    const end = this.follow(({ paused }) => {
      if (running === !paused)
        return;
      running = !paused;
      last = null;
      if (running)
        next = requestAnimationFrame(draw);
      else
        cancelAnimationFrame(next);
    });
    return () => {
      end();
      cancelAnimationFrame(next);
    };
  }
  /**
   * Listens to an event of the player: `pause`, `resume`, `sound`, `closing`, one of an addition, or `welcome` when a
   * player answers so late that the work began without it. The player waits up to two seconds for what a listener to
   * `closing` promises. Gives a function that ends it.
   */
  on(event, listener) {
    const all = this.#listeners.get(event) ?? /* @__PURE__ */ new Set();
    this.#listeners.set(event, all.add(listener));
    return () => all.delete(listener);
  }
  // --- What the work says ---
  /** Says how much is loaded, from 0 to 1. After it, the work has to say `ready`. */
  loading(progress) {
    const percent = Math.floor(Math.min(1, Math.max(0, progress || 0)) * 100);
    if (percent === this.#loaded)
      return;
    this.#loaded = percent;
    this.say("loading", { progress: percent / 100 });
  }
  /** Says that the first picture is there and the person can begin. */
  ready() {
    this.#loaded = -1;
    this.say("ready");
  }
  /** Says that a round, a story, a piece or a preview came to its end. `details` are for tests and editors. */
  finished(result, details) {
    this.say("finished", { result, ...details !== void 0 && { details } });
  }
  /** Sends an event, such as one of an addition. */
  say(event, about = {}) {
    const message = { event, with: about };
    if (this.#port)
      return this.#port.postMessage(message);
    if (event === "loading" && this.#said.at(-1)?.event === event)
      this.#said.pop();
    if (this.#said.length < MOST_SAID)
      this.#said.push(message);
  }
  // --- What the work asks ---
  /** Saves: any JSON value in a slot with a name. */
  saves = {
    list: async () => {
      const { saves } = await this.request("saves.list");
      for (const { slot, revision } of saves)
        this.#revisions.set(slot, revision);
      return saves;
    },
    /** What is in a slot, or `null`. */
    load: (slot) => this.#next(`save ${slot}`, async () => {
      const save = await this.request("saves.load", { slot });
      this.#revisions.set(slot, save?.revision ?? null);
      this.#unclear.delete(slot);
      return save;
    }),
    /**
     * Saves `data`, as `JSON.stringify` writes it. It is stored when the promise is fulfilled. When the slot has a save
     * that this page hasn't loaded, for example because another window wrote it, this fails with `conflict`, and with
     * `invalid` when JSON would lose something, such as what is in a `Map`. While one save is on its way, only the newest
     * of those after it is sent.
     */
    save: async (slot, data) => this.#newest(`save ${slot}`, copyOf(data), (_, newer) => newer, (newest) => this.#change("saves.save", slot, { data: newest })),
    /** Empties a slot that this page has loaded, listed or saved. */
    delete: (slot) => this.#next(`save ${slot}`, async () => {
      await this.#change("saves.delete", slot);
    })
  };
  /** Settings: small values that all windows and devices of the person share. */
  settings = {
    load: () => {
      const load = async () => (await this.request("settings.load")).settings;
      return this.#waiting.has("settings") ? this.#next("settings", load) : load();
    },
    /** Changes the settings that are named, and gives back all of them. `null` removes one. */
    update: async (changes) => this.#newest(
      "settings",
      // Checked before it joins others that wait, so that a wrong one fails alone.
      { ...changesOf({ changes }) },
      (older, newer) => ({ ...older, ...newer }),
      async (all) => {
        const answer = await this.request("settings.update", { changes: all });
        return answer.settings;
      }
    )
  };
  /** Scores: whole numbers on the boards of the contents list. */
  scores = {
    submit: (board, score) => this.request("scores.submit", { board, score }),
    mine: (board) => this.request("scores.mine", { board }),
    /** The best scores, at most 50. */
    top: async (board) => (await this.request("scores.top", { board })).entries
  };
  /** The achievements of the contents list. */
  achievements = {
    unlock: (id) => this.request("achievements.unlock", { id }),
    list: async () => (await this.request("achievements.list")).achievements
  };
  person = {
    /** The name that the person shows to this work, or `null`. */
    get: () => this.request("person.get")
  };
  /** Sends any request, such as one of an addition. Fails with a `RequestError`. */
  request(request, about = {}) {
    return this.#run(this.#send(request, about));
  }
  // --- Inside ---
  get #state() {
    const [paused, sound] = [this.#paused, this.#sound];
    return { paused, sound, audible: sound && !paused };
  }
  /** The player answered the greeting. Everything after it goes through the port. */
  #take(welcome, port) {
    if (!port || !VERSIONS.includes(welcome.version))
      return;
    this.welcome = welcome;
    this.#port = port;
    this.#send = (request, about) => this.#ask(port, request, about);
    this.#revisions.clear();
    this.#unclear.clear();
    port.onmessage = ({ data }) => this.#received(data);
    for (const message of this.#said.splice(0))
      port.postMessage(message);
    this.#hear("welcome", { ...welcome });
  }
  #ask(port, request, about) {
    return new Promise((done, fail) => {
      const send = () => {
        const id = ++this.#lastId;
        try {
          port.postMessage({ id, request, with: about });
          this.#open.set(id, { done, fail });
        } catch {
          fail(new RequestError("invalid", `${request} is asked with something that isn't JSON.`));
          this.#later.shift()?.();
        }
      };
      if (this.#open.size < MOST.open)
        send();
      else
        this.#later.push(send);
    });
  }
  #received(message) {
    if (!isObject(message))
      return;
    const { id, event, error } = message;
    const about = message["with"];
    if (typeof event === "string")
      return this.#hear(event, isObject(about) ? about : {});
    const asked = this.#open.get(id);
    if (!asked)
      return;
    this.#open.delete(id);
    this.#later.shift()?.();
    if (isObject(error))
      asked.fail(new RequestError(String(error["code"]), String(error["message"] ?? "")));
    else
      asked.done(message["result"]);
  }
  #hear(event, about) {
    const before = this.#state;
    if (event === "pause")
      this.#paused = true;
    if (event === "resume")
      this.#paused = false;
    if (event === "sound" && typeof about["on"] === "boolean")
      this.#sound = about["on"];
    if (event === "welcome") {
      this.#paused = about["paused"] === true;
      this.#sound = about["sound"] !== false;
    }
    const { paused, sound } = this.#state;
    if (paused !== before.paused || sound !== before.sound)
      for (const follower of [...this.#followers])
        this.#tell(follower);
    const listening = [...this.#listeners.get(event) ?? []].map((listener) => call(listener, about));
    if (event === "closing")
      void this.#close(listening);
  }
  #tell(follower) {
    const given = call(follower, this.#state);
    if (given instanceof Promise)
      given.catch((error) => {
        if (!(error instanceof DOMException && SILENT.includes(error.name)))
          reportError(error);
      });
  }
  /**
   * Calls the followers again once the browser allows sound. Not before the press has ended and is told to everyone: a follower that
   * writes into the button under the finger would take the click away from it.
   */
  #watchGestures() {
    const hear = () => {
      if (navigator.userActivation?.hasBeenActive === false)
        return;
      for (const gesture of GESTURES)
        removeEventListener(gesture, hear, { capture: true });
      setTimeout(() => {
        for (const follower of [...this.#followers])
          this.#tell(follower);
      });
    };
    for (const gesture of GESTURES)
      addEventListener(gesture, hear, { capture: true });
  }
  /** Says that everything is saved, once it is. */
  async #close(listening) {
    await Promise.allSettled(listening);
    do {
      await Promise.allSettled(this.#running);
      await nextTask();
    } while (this.#running.size);
    this.say("closed");
  }
  #run(promise) {
    const mine = promise.finally(() => this.#running.delete(mine));
    this.#running.add(mine);
    return mine;
  }
  /** Runs a job after those before it with the same name. */
  #next(name, job) {
    this.#waiting.delete(name);
    const turn = this.#turns.get(name) ?? inTurn();
    this.#turns.set(name, turn);
    return this.#run(turn(job));
  }
  /** The same for a change. While it waits, a newer one joins it. */
  #newest(name, value, join, job) {
    const before = this.#waiting.get(name);
    if (before) {
      before.value = join(before.value, value);
      return before.promise;
    }
    const waiting = { value };
    const promise = this.#next(name, () => {
      if (this.#waiting.get(name) === waiting)
        this.#waiting.delete(name);
      return job(waiting.value);
    });
    waiting.promise = promise;
    this.#waiting.set(name, waiting);
    return promise;
  }
  /**
   * Changes a slot. A change before it that ended without a clear answer goes first, once more: when it was done, the slot
   * has a revision that the work doesn't know, and the player gives it for the same request (MSG-15).
   */
  async #change(request, slot, more = {}) {
    const change = () => ({
      request,
      about: { slot, ...more, revision: this.#revisions.get(slot) ?? null }
    });
    const unclear = this.#unclear.get(slot);
    if (unclear && !isSame(unclear, change()))
      await this.#sendChange(unclear).catch((error) => {
        if (codeOf(error) === "busy" || !REFUSED.includes(codeOf(error)))
          throw error;
      });
    return this.#sendChange(change());
  }
  async #sendChange(change) {
    const { slot } = change.about;
    try {
      const saved = await this.request(change.request, change.about);
      this.#revisions.set(slot, saved?.revision ?? null);
      this.#unclear.delete(slot);
      return saved;
    } catch (error) {
      if (!REFUSED.includes(codeOf(error)))
        this.#unclear.set(slot, change);
      throw error;
    }
  }
  /** Tells the player where a script fails, and never the text of the error (MSG-24). */
  #watchErrors() {
    const known = /* @__PURE__ */ new Set();
    const tell = (error, address, line, column) => {
      let file = "";
      try {
        const url = new URL(address);
        if (url.origin === location.origin && url.protocol.startsWith("http"))
          file = decodeURIComponent(url.pathname.slice(1));
      } catch {
      }
      const name = error instanceof Error ? error.name : "";
      const kind = /^[A-Za-z][A-Za-z0-9]{0,39}$/.test(name) ? name : "Error";
      const about = { kind, file, line, column };
      const key = JSON.stringify(about);
      if (known.has(key) || known.size >= MOST_ERRORS)
        return;
      known.add(key);
      this.say("error", about);
    };
    addEventListener("error", ({ error, filename, lineno, colno }) => tell(error, filename, lineno, colno));
    addEventListener("unhandledrejection", ({ reason }) => {
      const stack = reason instanceof Error ? (reason.stack ?? "").replace(reason.message, "") : "";
      const [, address = "", line, column] = /(https?:\/\/[^\s()]+?):(\d+):(\d+)/.exec(stack) ?? [];
      tell(reason, address, Number(line ?? 0), Number(column ?? 0));
    });
  }
};
var codeOf = (error) => error instanceof RequestError ? error.code : "";
function call(listener, value) {
  try {
    return listener(value);
  } catch (error) {
    reportError(error);
    return void 0;
  }
}
var nextTask = () => new Promise((done) => {
  const { port1, port2 } = new MessageChannel();
  port1.onmessage = () => {
    port1.close();
    done();
  };
  port2.postMessage(null);
});
function copyOf(data) {
  const places = /* @__PURE__ */ new Map();
  try {
    const text = JSON.stringify(data, function(name, value) {
      const above = places.get(this);
      const place = above === void 0 ? "data" : above + stepTo(this, name);
      const lost = lostInJson(value);
      if (lost)
        refuse("invalid", `JSON can't hold ${lost}, which is in ${place.slice(0, 200)}.`);
      if (typeof value === "object")
        places.set(value, place);
      return value;
    });
    return JSON.parse(text);
  } catch (error) {
    if (error instanceof RequestError)
      throw error;
    return data;
  }
}
var stepTo = (above, name) => Array.isArray(above) ? `[${name}]` : /^[A-Za-z_$][\w$]*$/.test(name) ? `.${name}` : `[${JSON.stringify(name)}]`;
function lostInJson(value) {
  if (typeof value === "bigint")
    return "a BigInt";
  if (typeof value === "number")
    return Number.isFinite(value) ? "" : String(value);
  if (typeof value !== "object" || value === null || Array.isArray(value))
    return "";
  const name = Object.prototype.toString.call(value).slice("[object ".length, -1);
  const empty = ArrayBuffer.isView(value) || !Object.keys(value).length;
  return name !== "Object" && empty ? `this kind of object (${name})` : "";
}
function folder() {
  try {
    return new URL(".", import.meta.url).pathname;
  } catch {
    return "";
  }
}
function alone(preview) {
  let storage;
  try {
    storage = localStorage;
  } catch {
  }
  const services = {};
  if (storage) {
    const shelf = storageShelf(storage, `ayr ${folder()} `);
    services.saves = keepSaves(shelf, "0.0.0");
    services.settings = keepSettings(shelf);
  }
  const { names, answer } = createAnswers(services, { preview });
  return {
    names,
    send: async (request, about) => {
      const answered = await answer(request, about);
      if ("error" in answered)
        throw new RequestError(answered.error.code, answered.error.message);
      return answered.result;
    }
  };
}
var storageShelf = (storage, start) => shelfOn({
  get: (name) => {
    const text = storage.getItem(start + name);
    return text === null ? void 0 : JSON.parse(text);
  },
  names: () => Object.keys(storage).filter((name) => name.startsWith(start)).map((name) => name.slice(start.length)),
  write: (changes) => {
    const write = (texts2) => {
      for (const [name] of texts2)
        storage.removeItem(name);
      for (const [name, text] of texts2)
        if (text !== null)
          storage.setItem(name, text);
    };
    const texts = [...changes].map(([name, value]) => [
      start + name,
      value === void 0 ? null : JSON.stringify(value)
    ]);
    const before = texts.map(([name]) => [name, storage.getItem(name)]);
    try {
      write(texts);
    } catch {
      write(before);
      refuse("unavailable", "The browser has no space for it.");
    }
  }
});
export {
  RequestError,
  connect
};
