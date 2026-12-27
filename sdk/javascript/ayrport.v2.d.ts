// SPDX-License-Identifier: Apache-2.0
// Type declarations for the Ayrport game SDK v2 (ayrport.v2.js), which defines the global `Ayrport` when it is
// loaded with a <script> element before the game's own code. Reference this file from a TypeScript game with
// `/// <reference path="ayrport.v2.d.ts" />` or list it in the tsconfig's "files"; it declares no module.
// Contract: docs/game-services.md. Every result is data the trusted host sent; every failure is an AyrportError.

declare namespace Ayrport {
  /** JSON as it travels through the bridge. */
  type Json = null | boolean | number | string | Json[] | { [key: string]: Json };
  type JsonObject = { [key: string]: Json };
  /** An ISO 8601 timestamp, as the server sends it. */
  type Timestamp = string;

  /**
   * The codes an operation can fail with; docs/game-services.md ("Errors") says what each means and whether to retry.
   * The SDK's own: `unavailable` (not inside Ayrport, or not configured), `unsupported-method`, `busy` (32 requests
   * pending), `invalid-request`, `invalid-preferences`, `invalid-achievement`, `too-large`, `timeout` (15 s without an
   * answer) and `session-ended` (the launch was invalidated). The rest come from the host and the server, and a newer
   * host may add codes, so keep a default branch.
   */
  type ErrorCode =
    | 'unavailable'
    | 'unsupported-method'
    | 'busy'
    | 'invalid-request'
    | 'invalid-preferences'
    | 'timeout'
    | 'session-ended'
    | 'sign-in-required'
    | 'forbidden'
    | 'conflict'
    | 'quota-exceeded'
    | 'rate-limited'
    | 'invalid-board'
    | 'invalid-score'
    | 'unknown-board'
    | 'board-limit'
    | 'invalid-achievement'
    | 'unknown-achievement'
    | 'room-not-found'
    | 'room-full'
    | 'room-limit'
    | 'invalid-cursor'
    | 'invalid-message'
    | 'request-key-reused'
    | 'not-connected'
    | 'not-found'
    | 'too-large'
    | (string & {});

  /** How every operation fails: an Error with a stable code. */
  interface AyrportError extends Error {
    readonly code: ErrorCode;
  }

  /** What this launch may use. They describe the signed-in launch; the server still checks every call. */
  interface Capabilities {
    canSave: boolean;
    /** Guest browser storage for loadSave, save and deleteSave on the "autosave" slot only. */
    canAutosaveLocally?: boolean;
    canPreferences: boolean;
    /** A guest's settings, kept in this browser: `preferences.load` and `preferences.update` work the same way. */
    canPreferencesLocally?: boolean;
    canSubmitScores: boolean;
    canMultiplayer: boolean;
    canAchievements: boolean;
    /** Save slots per player and game. */
    maxSlots: number;
    multiplayer: {
      durableMessages: boolean;
      realtime: boolean;
      maxPlayers: number;
      /** The largest room message or live event, in UTF-8 bytes of its JSON. */
      messageBytes: number;
      eventsPerSecond: number;
    };
  }

  /** The player, as this game sees them: a pseudonym that is stable per game and means nothing to another game. */
  interface Player {
    playerId: string;
  }

  /** `player()`: the player's id in this game, and their handle once they show their name in games (null: anonymous). */
  interface CurrentPlayer extends Player {
    name: string | null;
  }

  /** A save slot's contents. `revision` is an opaque string: pass it back as `expectedRevision`. */
  interface Save<T extends Json = Json> {
    data: T;
    revision: string;
    updatedAt: Timestamp;
  }

  /** A slot without its data: what `saves.list()` and `saves.save()` return. */
  interface SaveSummary {
    slot: string;
    revision: string;
    updatedAt: Timestamp;
  }

  interface SlotOptions {
    /** 1 to 64 letters, digits, `_` or `-`. */
    slot: string;
  }

  interface SaveOptions<T extends Json = Json> extends SlotOptions {
    /** At most 1 MiB of UTF-8 JSON. */
    data: T;
    /** null creates the slot (and fails with `conflict` if it exists); a revision replaces exactly that revision. */
    expectedRevision: string | null;
    /** Makes a retry safe: the same key with the same write answers the first result. At most 128 characters. */
    requestKey?: string;
  }

  interface DeleteSaveOptions extends SlotOptions {
    expectedRevision: string;
  }

  type PreferenceValue = boolean | number | string;

  interface Preferences {
    data: { [key: string]: PreferenceValue };
    /** Goes up with every change; an observation marker, not a precondition. */
    revision: number;
    updatedAt: Timestamp | null;
  }

  interface PreferencesUpdate {
    /**
     * Changed keys only. A null value deletes a setting. At most 32 keys of `[A-Za-z][A-Za-z0-9_-]{0,31}` (not
     * `constructor` or `prototype`), strings up to 128 characters, finite numbers, and 4 KiB of UTF-8 JSON.
     */
    patch: { [key: string]: PreferenceValue | null };
  }

  interface BoardOptions {
    /**
     * 1 to 32 letters, digits, `_` or `-`: a board that the studio made (at most 32 per game). Players' scores on any
     * other are `unknown-board`; in a preview the first score makes the board. Without a studio title the game's page
     * shows the key with `_` and `-` as spaces.
     */
    board: string;
  }

  interface ScoreOptions extends BoardOptions {
    /** An integer from -1e12 to 1e12: milliseconds on a time board, the value times 10^decimals on a decimal one. */
    score: number;
  }

  /** Higher wins (`descending`, the default) or lower wins (`ascending`), as the studio set the board. */
  type BoardOrder = 'descending' | 'ascending';

  /** How a board's integer scores read: as they are, as milliseconds, or over 10^decimals. */
  type BoardFormat = 'integer' | 'time' | 'decimal';

  /** What `scores.format` needs: a leaderboard answer has both. */
  interface BoardDisplay {
    format: BoardFormat;
    /** 1 to 4 on a decimal board, else 0. */
    decimals: number;
  }

  interface ScoreEntry {
    playerId: string;
    score: number;
    updatedAt: Timestamp;
  }

  interface RankedScoreEntry extends ScoreEntry {
    /** 1 + the players with a better score: equal scores share a rank. */
    rank: number;
  }

  interface LeaderboardEntry extends RankedScoreEntry {
    /** Their handle once they show their name in games, or null: show them as anonymous. */
    name: string | null;
  }

  interface SubmittedScore extends ScoreEntry {
    /** True when this score became the player's best (their first, or better by the board's order). */
    improved: boolean;
  }

  interface Leaderboard extends BoardDisplay {
    board: string;
    /** The studio's title, or the key made readable. */
    title: string;
    /** The top 50, best first by `order`. */
    entries: LeaderboardEntry[];
    order: BoardOrder;
    /** Scores are reported by the game, never verified by the server. */
    verified: false;
  }

  interface RoomOptions {
    roomId: string;
  }

  interface ReadRoomOptions extends RoomOptions {
    /** The `cursor` of the last read; only later messages come back. */
    after?: number;
  }

  interface SendMessageOptions extends RoomOptions {
    /** 1 to 64 letters, digits, `_` or `-`; a retry with the same ID and data is not sent twice. */
    requestId: string;
    /** At most 2 KiB of UTF-8 JSON. */
    data: JsonObject;
  }

  interface RoomMessage {
    sequence: number;
    playerId: string;
    data: JsonObject;
  }

  interface Room {
    roomId: string;
    /** When the room closes: an hour after a player was last there. It moves while somebody plays. */
    expiresAt: Timestamp;
    maxPlayers: number;
    /** The sequence of the newest message: pass it as `after` to the next read. */
    cursor: number;
    /** True when messages after your cursor were dropped from the 64 kept: resynchronize with the other players. */
    resetRequired: boolean;
    players: Player[];
    messages: RoomMessage[];
  }

  /** A live event another player (or this one) broadcast in the connected room. */
  interface LiveMessage {
    type: 'message';
    roomId: string;
    playerId: string;
    data: JsonObject;
  }

  interface Disconnected {
    roomId: string;
  }

  /** Removes the handler it was returned for. */
  type Unsubscribe = () => void;

  interface Saves {
    /** The slot, or null when it doesn't exist. */
    load<T extends Json = Json>(options: SlotOptions): Promise<Save<T> | null>;
    save<T extends Json = Json>(options: SaveOptions<T>): Promise<SaveSummary>;
    list(): Promise<SaveSummary[]>;
    delete(options: DeleteSaveOptions): Promise<{ deleted: true }>;
  }

  interface PreferencesApi {
    load(): Promise<Preferences>;
    /** Rejects with `invalid-preferences` before sending a patch outside the limits. */
    update(options: PreferencesUpdate): Promise<Preferences>;
  }

  interface Scores {
    /** Keeps the player's best score on the board by its order (highest, or lowest on an ascending board). */
    submit(options: ScoreOptions): Promise<SubmittedScore>;
    /** The player's best and rank, or `{ score: null }` without one. */
    mine(options: BoardOptions): Promise<RankedScoreEntry | { score: null }>;
    leaderboard(options: BoardOptions): Promise<Leaderboard>;
    /**
     * A score as the board reads, with no request: `integer` 12,345; `time` (milliseconds) 1:23.456 or 1:02:03.456;
     * `decimal` 12.34. Pass the leaderboard answer. Throws a TypeError for anything but a finite number.
     */
    format(score: number, board: BoardDisplay): string;
  }

  /** One of the game's achievements, as defined in the studio. */
  interface Achievement {
    id: string;
    name: string;
    description: string | null;
    /** Hidden achievements stay off the game page until the player unlocks them; the game decides how it shows them. */
    hidden: boolean;
    unlocked: boolean;
    /** ISO 8601, when the player first unlocked it; null while locked. */
    unlockedAt: string | null;
  }

  interface AchievementList {
    /** In the studio's order. */
    achievements: Achievement[];
    unlocked: number;
    total: number;
  }

  interface AchievementUnlock {
    id: string;
    name: string;
    /** ISO 8601, when the player first unlocked it. */
    unlockedAt: string;
    /** True for the call that unlocked it; Ayrport then shows the player a short notice. */
    newlyUnlocked: boolean;
  }

  interface Achievements {
    /**
     * Unlocks one of the game's achievements for the player, once (later calls answer the first unlock). Rejects with
     * `invalid-achievement` before sending an id outside 1 to 32 letters, digits, `_` or `-`, and `unknown-achievement`
     * for an id the game's achievements don't have.
     */
    unlock(id: string): Promise<AchievementUnlock>;
    list(): Promise<AchievementList>;
  }

  interface Multiplayer {
    create(): Promise<Room>;
    join(options: RoomOptions): Promise<Room>;
    read(options: ReadRoomOptions): Promise<Room>;
    send(options: SendMessageOptions): Promise<Room>;
    leave(options: RoomOptions): Promise<{ left: true }>;
    /** The room of the invitation link the player opened the game with: join it. Null when they came without one. */
    invitation(): Promise<RoomOptions | null>;
    /**
     * Opens Ayrport's dialog with a link that opens this game and brings a friend into the room. Resolves once the
     * dialog is open; `busy` when another one is.
     */
    invite(options: RoomOptions): Promise<{ opened: true }>;
    /** Opens the room's live connection (one per launch); resolves once it is connected. */
    connect(options: RoomOptions): Promise<{ connected: true; roomId: string }>;
    /** Resolves when the host has queued the event, not when other players received it. */
    broadcast(data: JsonObject): Promise<{ sent: true }>;
    disconnect(): Promise<{ disconnected: true }>;
    onMessage(handler: (message: LiveMessage) => void): Unsubscribe;
    onDisconnect(handler: (event: Disconnected) => void): Unsubscribe;
  }

  /**
   * Tells Ayrport's player how the game is starting: it shows a loading bar while the game reports progress and
   * records how long the game took to become playable. Both are fire and forget, and do nothing outside Ayrport.
   */
  interface Game {
    /** Project challenge slug for an embedded Explore launch, otherwise null. Full-game services are off during a challenge. */
    readonly gamelet: string | null;
    /**
     * Loading progress from 0 to 1 (clamped). Only whole percents that go up are sent, and nothing after `ready()`;
     * returns whether this call sent one. Throws a TypeError for anything but a finite number.
     */
    loadingProgress(fraction: number): boolean;
    /** The game can be played now. Only the first call counts; returns whether this one was sent. */
    ready(): boolean;
  }

  interface StorageMirrorOptions {
    /** The keys to mirror: those starting with a prefix (default `''`: every key), or those a function accepts. */
    keys?: string | ((key: string) => boolean);
    /** The save slot that holds them. Default `ayrport-storage`; it counts toward the game's 10 slots. */
    slot?: string;
    /** Called for each save that failed; without it the SDK logs a warning. */
    onError?: (error: AyrportError) => void;
  }

  type StorageMirrorReason =
    | 'unavailable'
    | 'no-cloud-saves'
    | 'slot-in-use'
    | 'storage-blocked'
    | 'storage-full'
    | ErrorCode;

  type StorageMirrorStatus =
    | { mirrored: true; restored: number }
    | { mirrored: false; restored: 0; reason: StorageMirrorReason };

  /**
   * Keeps the game's `localStorage` keys in a cloud save for signed-in players. Every launch has an origin of its
   * own, so `localStorage` starts empty each time.
   */
  interface StorageMirror {
    /**
     * Restores the saved keys into `localStorage` (call it before the game reads them, and wait for it), then saves
     * changes a second after they stop, at most every five seconds, and at once when the page is hidden. Resolves
     * `mirrored: false` with a reason for guests, outside Ayrport, or when the slot holds other data; rejects with a
     * TypeError for invalid options and `busy` while a mirror runs.
     */
    mirror(options?: StorageMirrorOptions): Promise<StorageMirrorStatus>;
    /** Saves pending changes now; resolves false when nothing is mirrored. */
    flush(): Promise<boolean>;
    /** Stops mirroring without saving (call `flush()` first to keep the latest changes). */
    stop(): void;
  }

  interface Sdk {
    readonly version: 2;
    /**
     * Points the SDK at its host. The SDK does this itself from the launch; it is for a host that passes the values
     * another way. Returns false, and changes nothing, once configured or for an invalid origin or nonce.
     */
    configure(origin: string, nonce: string): boolean;
    capabilities(): Promise<Capabilities>;
    player(): Promise<CurrentPlayer>;
    readonly game: Game;
    readonly storage: StorageMirror;
    readonly saves: Saves;
    readonly preferences: PreferencesApi;
    readonly scores: Scores;
    readonly achievements: Achievements;
    readonly multiplayer: Multiplayer;
  }
}

declare var Ayrport: Ayrport.Sdk;
