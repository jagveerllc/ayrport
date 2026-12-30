// The pinned SDK's Effect adapter asks to allow extension loading and then disables
// it after opening. Node permissions require it disabled at construction as well.
import { DatabaseSync as SQLite } from 'node:sqlite';
export { backup } from 'node:sqlite';
export class DatabaseSync extends SQLite {
  constructor(path, options) { super(path, { ...options, allowExtension: false }); }
}
