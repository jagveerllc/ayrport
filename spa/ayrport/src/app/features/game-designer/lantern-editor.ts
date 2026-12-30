import { Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Icon } from '@/shared/components/icon';
import {
  arc,
  COLS,
  ROWS,
  unreachable,
  type Entity,
  type Kind,
  type LanternProject,
  type Level,
  type Point,
  type Rule,
} from './lantern';

export interface TestStart {
  level?: string;
  spawn?: Point;
  challenge?: boolean;
}

type Tool = Kind | 'inspect' | 'solid' | 'erase';
const same = (a: Point, b: Point) => a.x === b.x && a.y === b.y;
const at = (room: Level, point: Point) => room.entities.find((e) => same(e, point));
function nextId(items: { id: string }[], prefix: string) {
  let n = 1;
  while (items.some((item) => item.id === prefix + '-' + n)) n++;
  return prefix + '-' + n;
}

const tools: { id: Tool; label: string; hint: string }[] = [
  {
    id: 'inspect',
    label: 'Select',
    hint: 'Select an object to move it, or a clear cell to try a jump.',
  },
  { id: 'solid', label: 'Tile', hint: 'Paint solid ground. Hold the mouse and drag for a row.' },
  {
    id: 'erase',
    label: 'Erase',
    hint: 'Remove a tile or an object. Other rules stay for you to repair.',
  },
  { id: 'spawn', label: 'Start', hint: 'Choose where the player enters this level.' },
  { id: 'exit', label: 'Exit', hint: 'Place the exit to the next level. The final exit wins.' },
  { id: 'plate', label: 'Plate', hint: 'Place a pressure plate and choose a door in Rules.' },
  { id: 'door', label: 'Door', hint: 'Place a closed door and add a rule to open it.' },
  { id: 'platform', label: 'Platform', hint: 'Choose the start and end of a moving platform.' },
  {
    id: 'checkpoint',
    label: 'Checkpoint',
    hint: 'Place a safe point for the player to return to.',
  },
  { id: 'lantern', label: 'Lantern', hint: 'Collect lanterns to open doors with a rule.' },
];

@Component({
  selector: 'app-lantern-editor',
  imports: [FormsModule, Icon],
  templateUrl: './lantern-editor.html',
  styleUrl: './lantern-editor.css',
})
export class LanternEditor {
  readonly project = input.required<LanternProject>();
  readonly blocked = input(false);
  readonly changed = output<LanternProject>();
  readonly test = output<TestStart>();

  protected readonly tools = tools;
  protected readonly tool = signal(tools[0]);
  private readonly selected = signal('');
  protected readonly room = computed(
    () => this.project().levels.find((l) => l.id === this.selected()) ?? this.project().levels[0]
  );
  protected readonly index = computed(() => this.project().levels.indexOf(this.room()));
  protected readonly cursor = signal<Point>({ x: 1, y: 8 });
  protected readonly object = computed(() => at(this.room(), this.cursor()));
  protected readonly point = signal<{ mode: 'move' | 'route'; id: string } | null>(null);
  protected readonly message = signal('');
  protected readonly guides = signal(true);
  protected readonly cells = computed(() => {
    const room = this.room();
    const missed = new Set(unreachable(room, this.project().jump).map((e) => e.id));
    return Array.from({ length: COLS * ROWS }, (_, i) => {
      const x = i % COLS,
        y = Math.floor(i / COLS);
      const entity = at(room, { x, y });
      const kind = entity?.kind ?? (room.tiles[y][x] === '#' ? 'solid' : 'air');
      const name = entity ? entity.kind + ' ' + entity.id : kind;
      const unreachable = !!entity && missed.has(entity.id);
      return {
        x,
        y,
        kind,
        unreachable,
        label: `${x + 1}, ${y + 1} · ${name}${unreachable ? ' · unreachable' : ''}`,
      };
    });
  });
  protected readonly paths = computed(() => {
    const room = this.room();
    const paths: { a: Point; b: Point; route: boolean }[] = [];
    for (const e of room.entities) if (e.to) paths.push({ a: e, b: e.to, route: true });
    for (const r of room.rules) {
      const a = room.entities.find((e) => e.id === r.source);
      const b = room.entities.find((e) => e.id === r.door);
      if (a && b) paths.push({ a, b, route: false });
    }
    return paths;
  });
  protected readonly jump = computed(() => {
    const { x, y } = this.cursor();
    return arc(this.project().jump)
      .map((p) => `${x + 0.5 + (x < COLS / 2 ? p.x : -p.x)},${y + 0.5 + p.y}`)
      .join(' ');
  });
  protected readonly plates = computed(() =>
    this.room().entities.filter((e) => e.kind === 'plate')
  );
  protected readonly doors = computed(() => this.room().entities.filter((e) => e.kind === 'door'));
  protected readonly same = same;

  protected select(id: string) {
    this.selected.set(id);
    this.reset();
    const start = this.room().entities.find((e) => e.kind === 'spawn');
    this.cursor.set(start ? { x: start.x, y: start.y } : { x: 1, y: 8 });
  }

  protected reset(tool = tools[0]) {
    this.point.set(null);
    this.message.set('');
    this.tool.set(tool);
  }

  protected edit(fields: Partial<LanternProject>) {
    this.changed.emit({ ...this.project(), ...fields });
  }

  protected level(fields: Partial<Level>) {
    this.edit({
      levels: this.project().levels.map((l) => (l === this.room() ? { ...l, ...fields } : l)),
    });
  }

  protected challenge(fields: Partial<LanternProject['challenge']>) {
    this.edit({ challenge: { ...this.project().challenge, ...fields } });
  }

  protected arrange(action: 'duplicate' | 'delete' | 1 | -1) {
    const levels = [...this.project().levels];
    const pos = this.index();
    const current = this.room();
    if (action === 'duplicate') {
      if (levels.length >= 8) return;
      const copy = {
        ...structuredClone(current),
        id: nextId(levels, 'room'),
        name: current.name.slice(0, 33) + ' · Copy',
      };
      levels.splice(pos + 1, 0, copy);
      this.selected.set(copy.id);
    } else if (action === 'delete') {
      if (levels.length === 1 || this.project().challenge.level === current.id) return;
      levels.splice(pos, 1);
      this.selected.set(levels[Math.min(pos, levels.length - 1)].id);
    } else {
      if (!levels[pos + action]) return;
      levels.splice(pos, 1);
      levels.splice(pos + action, 0, current);
      this.selected.set(current.id);
    }
    this.reset();
    this.edit({ levels });
  }

  protected arrows(event: KeyboardEvent, cell: Point) {
    const { x, y } = cell;
    const move: Record<string, Point> = {
      ArrowUp: { x, y: y - 1 },
      ArrowDown: { x, y: y + 1 },
      ArrowLeft: { x: x - 1, y },
      ArrowRight: { x: x + 1, y },
    };
    if (event.key === 'Escape') this.reset();
    const dest = move[event.key];
    if (!dest) return;
    event.preventDefault();
    if (dest.x < 0 || dest.x >= COLS || dest.y < 0 || dest.y >= ROWS) return;
    this.cursor.set(dest);
    const board = (event.target as HTMLElement).parentElement;
    board?.querySelectorAll('button')[dest.y * COLS + dest.x]?.focus();
  }

  protected drag(event: PointerEvent, cell: Point) {
    if (
      event.pointerType === 'mouse' &&
      event.buttons === 1 &&
      ['solid', 'erase'].includes(this.tool().id)
    )
      this.paint(cell);
  }

  protected paint({ x, y }: Point) {
    const pos = { x, y };
    this.cursor.set(pos);
    this.message.set('');
    const tool = this.tool().id;
    const target = this.point();
    const room = this.room();
    const here = at(room, pos);
    if (!target && tool === 'inspect') return;
    if (here && tool !== 'erase' && !(target?.mode === 'route' && here.id !== target.id)) {
      this.message.set('This space is occupied. Select the object to move it first.');
      return;
    }
    if (target) {
      if (room.tiles[y][x] === '#') return this.message.set('Choose open space.');
      this.level({
        entities: room.entities.map((e) =>
          e.id !== target.id ? e : target.mode === 'route' ? { ...e, to: pos } : { ...e, ...pos }
        ),
      });
      this.reset();
      return;
    }
    if (tool === 'inspect') return;
    if (tool === 'solid' || tool === 'erase') {
      if (
        (here?.kind === 'spawn' || here?.kind === 'exit') &&
        room.entities.filter((e) => e.kind === here.kind).length === 1
      )
        return this.message.set('Use Start or Exit to move this object.');
      const tiles = [...room.tiles];
      const row = tiles[y];
      tiles[y] = row.slice(0, x) + (tool === 'solid' ? '#' : '.') + row.slice(x + 1);
      if (row !== tiles[y] || here)
        this.level({ tiles, entities: room.entities.filter((e) => e !== here) });
      return;
    }
    if (room.tiles[y][x] === '#') return this.message.set('Erase the solid tile first.');
    if ((tool === 'spawn' || tool === 'exit') && room.entities.some((e) => e.kind === tool)) {
      this.level({ entities: room.entities.map((e) => (e.kind === tool ? { ...e, ...pos } : e)) });
    } else {
      if (room.entities.length >= 40) return this.message.set('A room can hold 40 objects.');
      const id = nextId(room.entities, tool);
      const entity: Entity = { id, kind: tool, x, y };
      if (tool === 'platform') {
        entity.to = { x: x < COLS - 1 ? x + 1 : x - 1, y };
        this.point.set({ id, mode: 'route' });
      }
      this.level({ entities: [...room.entities, entity] });
    }
  }

  protected integer(value: number | null) {
    return Number.isSafeInteger(value) ? value! : 0;
  }

  protected addRule() {
    const rules = this.room().rules;
    const plate = this.object()?.kind === 'plate' ? this.object() : this.plates()[0];
    const door = this.object()?.kind === 'door' ? this.object() : this.doors()[0];
    if (!door || rules.length >= 16) return;
    const rule: Rule = {
      id: nextId(rules, 'rule'),
      trigger: plate ? 'plate' : 'collect',
      count: 1,
      door: door.id,
      seconds: 0,
    };
    if (plate) rule.source = plate.id;
    this.level({ rules: [...rules, rule] });
  }

  protected rule(rule: Rule, fields?: Partial<Rule>) {
    if (!fields) return this.level({ rules: this.room().rules.filter((r) => r !== rule) });
    const next = { ...rule, ...fields };
    if (next.trigger === 'plate') next.count = 1;
    else delete next.source;
    this.level({ rules: this.room().rules.map((r) => (r === rule ? next : r)) });
  }
}
