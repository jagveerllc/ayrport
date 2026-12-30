/**
 * Types for Ayrport's API responses that more than one feature reads. A page's
 * own response types stay next to that page.
 */

import type { Workspace as SharedWorkspace } from '@jagveerllc/platform/shell';

/** A workspace with the current user's role (`GET /api/workspaces`). */
export interface Workspace extends SharedWorkspace {
  /** The workspace may publish titles now. Never for Viewers. */
  canPublish: boolean;
  /** The exclusive paid-through boundary (ISO 8601, UTC), or null. */
  paidThrough: string | null;
}

export type InvitationStatus = 'Pending' | 'Accepted' | 'Declined' | 'Revoked' | 'Expired';

/** One saved slot of the signed-in player (`GET /api/me/saves`). `revision` is its ETag. */
export interface MySave {
  kind: PublicationKind;
  gameId: string;
  gameTitle: string;
  slot: string;
  revision: string;
  updatedAt: string;
}

/**
 * Someone a game is shared with, as its editors list them: the address they were invited at, never who they
 * are. `id` is opaque (revoke by it).
 */
export interface PersonShare {
  id: string;
  email: string;
  expiresAt: string | null;
}

/** A pending invitation to play a game, sent to an email address as a link. */
export interface ShareInvitation {
  id: string;
  email: string;
  status: InvitationStatus;
  invitedBy: string | null;
  createdAt: string;
  expiresAt: string;
  /** When the play access it grants ends; null for no end. */
  accessExpiresAt: string | null;
  /** When the person asked for a new one, after it expired. */
  askedAt: string | null;
}

/** The answer to creating a share invitation: the only time its token and link are shown. */
export interface CreatedShareInvitation extends ShareInvitation {
  token: string;
  link: string;
  /** False when no email went to the address: the editor sends the link. */
  emailed: boolean;
}

/**
 * A share invitation addressed to the signed-in person's verified email (`GET /api/share-invitations`): pending, or
 * expired in the last 30 days. For an expired one `askedAt` is when they asked for a new one.
 */
export interface ReceivedShareInvitation {
  kind: PublicationKind;
  id: string;
  gameId: string;
  gameTitle: string;
  email: string;
  status: InvitationStatus;
  invitedBy: string | null;
  createdAt: string;
  expiresAt: string;
  accessExpiresAt: string | null;
  askedAt: string | null;
}

/** A title someone shared with the signed-in person (`GET /api/me/shares`). `expiresAt` is when their access ends. */
export interface SharedTitle {
  gameId: string;
  gameTitle: string;
  kind: PublicationKind;
  sharedBy: string | null;
  expiresAt: string | null;
}

/** What `POST /api/me/data/delete` removed; a repeated deletion answers with zeros. */
export interface DeletedData {
  deleted: {
    saves: number;
    preferences: number;
    scores: number;
    rooms: number;
    playGrants: number;
    invitations: number;
    launches: number;
    /** Games removed from their "Recently played". */
    playHistory: number;
    /** API keys they made, in any workspace. */
    apiKeys: number;
    /** Games they had liked. */
    likes: number;
    /** Achievements they unlocked, in every game. */
    achievements: number;
  };
}

/** What accepting a share invitation gave the person: play access to the game, until `expiresAt` when set. */
export interface AcceptedShare {
  kind: PublicationKind;
  gameId: string;
  expiresAt: string | null;
}

export type PublicationKind = 'game' | 'story' | 'poem' | 'image' | 'track';

/** Who a title is for, as its publisher says. */
export type Suitability = 'general' | 'mature';

/** Who made a story, poem, graphic or track, and how. A game has none. */
export interface WorkMetadata {
  author: string;
  language: string;
  credits: string;
  license: string;
  /** How it was made. */
  process: string;
  accessibility: string[];
  /** How long a story takes to read. 0 for the other kinds. */
  minutes: number;
  /** A story that is read aloud. */
  narrated: boolean;
}
