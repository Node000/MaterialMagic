import { DIRECTIONS } from './constants.js';
import { validateFloorFile } from './floor-file.js';
import { edgeKey, positionKey } from './strip-edges.js';

const STEPS = ['N', 'E', 'S', 'W'];
export const EXPLORATION_RADIUS = 2;

function directionFor(dx, dy) {
  for (const [id, direction] of Object.entries(DIRECTIONS)) {
    if (direction.dx === dx && direction.dy === dy) return id;
  }
  throw new Error(`Not a cardinal direction: ${dx},${dy}`);
}

/** A private walk on canonical physical cells/edges, independent of the preview and draft. */
export class FloorExploration {
  #cells;
  #edges;
  #current;
  #visited = new Set();

  constructor(floor) {
    validateFloorFile(floor);
    this.#cells = new Map(floor.cells.map((cell) => [positionKey(cell.x, cell.y), cell]));
    this.#edges = new Map(floor.edges.map(({ x, y, dir, type }) => [edgeKey(x, y, dir), type]));
    this.#current = this.#cells.get(positionKey(floor.spawn.x, floor.spawn.y));
    this.#visited.add(positionKey(this.#current.x, this.#current.y));
  }

  #next(cell, dir) {
    const type = this.#edges.get(edgeKey(cell.x, cell.y, dir));
    if (type !== 'open' && type !== 'door') return null;
    const { dx, dy } = DIRECTIONS[dir];
    return this.#cells.get(positionKey(cell.x + dx, cell.y + dy)) ?? null;
  }

  #openEdge(x, y, dir) {
    const type = this.#edges.get(edgeKey(x, y, dir));
    return type === 'open' || type === 'door';
  }

  // Walk the cell-centre line. A diagonal step needs both orthogonal edges clear,
  // so a wall corner cannot leak sight into the cell behind it.
  #canSee(x, y) {
    const startX = this.#current.x;
    const startY = this.#current.y;
    if (x === startX && y === startY) return true;
    if (Math.abs(x - startX) + Math.abs(y - startY) > EXPLORATION_RADIUS) return false;

    let cx = startX;
    let cy = startY;
    const dx = Math.abs(x - cx);
    const dy = Math.abs(y - cy);
    const sx = Math.sign(x - cx);
    const sy = Math.sign(y - cy);
    let error = dx - dy;

    while (cx !== x || cy !== y) {
      const doubled = 2 * error;
      let nx = cx;
      let ny = cy;
      if (doubled > -dy) {
        nx += sx;
        error -= dy;
      }
      if (doubled < dx) {
        ny += sy;
        error += dx;
      }
      if (nx === cx && ny === cy) return false;

      if (nx !== cx && !this.#openEdge(cx, cy, directionFor(nx - cx, 0))) return false;
      if (ny !== cy && !this.#openEdge(cx, cy, directionFor(0, ny - cy))) return false;
      cx = nx;
      cy = ny;
    }
    return true;
  }

  #visibleKeys() {
    const keys = new Set();
    for (let ox = -EXPLORATION_RADIUS; ox <= EXPLORATION_RADIUS; ox += 1) {
      for (let oy = -EXPLORATION_RADIUS; oy <= EXPLORATION_RADIUS; oy += 1) {
        if (Math.abs(ox) + Math.abs(oy) > EXPLORATION_RADIUS) continue;
        const x = this.#current.x + ox;
        const y = this.#current.y + oy;
        const key = positionKey(x, y);
        if (!this.#cells.has(key) || !this.#canSee(x, y)) continue;
        keys.add(key);
      }
    }
    return keys;
  }

  #borders(cell, explored) {
    const borders = {};
    for (const dir of STEPS) {
      const { dx, dy } = DIRECTIONS[dir];
      const neighborKey = positionKey(cell.x + dx, cell.y + dy);
      if (!this.#cells.has(neighborKey)) {
        borders[dir] = explored ? 'wall' : 'outline';
        continue;
      }
      if (!explored) continue;

      const edge = this.#edges.get(edgeKey(cell.x, cell.y, dir)) ?? 'wall';
      // A known cell remembers the wall it has seen. An open edge beyond the
      // explored boundary stays fogged until the neighbouring cell is seen.
      borders[dir] = this.#visited.has(neighborKey)
        ? edge
        : edge === 'wall' ? 'wall' : 'fog';
    }
    return borders;
  }

  move(dir) {
    if (!STEPS.includes(dir)) return false;
    const next = this.#next(this.#current, dir);
    if (!next) return false;
    this.#current = next;
    this.#visited.add(positionKey(next.x, next.y));
    return true;
  }

  view() {
    const visibleKeys = this.#visibleKeys();
    for (const key of visibleKeys) this.#visited.add(key);

    const cells = [];
    // Keep the entire footprint fixed; fog conceals contents and interior walls/doors, not geometry.
    for (const [key, cell] of this.#cells) {
      const { x, y } = cell;
      const visible = visibleKeys.has(key);
      const explored = this.#visited.has(key);
      const borders = this.#borders(cell, explored);
      if (visible) {
        cells.push({ x, y, visible, explored, current: cell === this.#current, type: cell.type, enemyLevel: cell.enemyLevel, borders });
      } else if (explored) {
        cells.push({ x, y, visible, explored, type: cell.type, enemyLevel: cell.enemyLevel, borders });
      } else {
        cells.push({ x, y, visible, explored, borders });
      }
    }
    return cells;
  }
}

export function explorationDirection(event) {
  if (event.defaultPrevented || event.isComposing || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return null;
  switch (event.key?.toLowerCase()) {
    case 'w': case 'arrowup': return 'N';
    case 'd': case 'arrowright': return 'E';
    case 's': case 'arrowdown': return 'S';
    case 'a': case 'arrowleft': return 'W';
    default: return null;
  }
}
