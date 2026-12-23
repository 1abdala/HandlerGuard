import type { Builder } from '../build'
import { DECK_Y, FLOOR_Y } from '../layout'
import { ContactShadow } from '../Studio'
import { Static } from './Static'

const BELT_TOP = -0.36
const HALF_W = 0.34

/**
 * Belt conveyor stub: side rails, belt, end rollers, guide rails, a photo-eye and a geared motor. `outward` is +1 when the
 * stub leaves the machine towards +x. The belt is static: the simulator does not model material flow on it.
 */
function conveyor(b: Builder, x0: number, x1: number, z: number, outward: number, trays: number[]): void {
  const len = x1 - x0
  const xc = (x0 + x1) / 2
  for (const sz of [-1, 1]) {
    b.box('alu', [xc, BELT_TOP - 0.075, z + sz * HALF_W], [len, 0.15, 0.04], 0.008)
    b.box('alu', [xc, BELT_TOP + 0.045, z + sz * (HALF_W - 0.045)], [len, 0.05, 0.02], 0.004)
  }
  b.box('rubber', [xc, BELT_TOP - 0.012, z], [len - 0.04, 0.022, 2 * HALF_W - 0.08], 0.006)
  b.box('graphite', [xc, BELT_TOP - 0.15, z], [len - 0.1, 0.03, 2 * HALF_W - 0.06], 0.006)
  for (const x of [x0 + 0.05, x1 - 0.05])
    b.cyl('steel', [x, BELT_TOP - 0.03, z], 0.045, 2 * HALF_W - 0.04, 'z', 20)
  const outer = outward > 0 ? x1 : x0
  b.cyl('graphite', [outer - outward * 0.12, BELT_TOP - 0.1, z - HALF_W - 0.17], 0.09, 0.28, 'z', 24)
  b.cyl('aluDark', [outer - outward * 0.12, BELT_TOP - 0.1, z - HALF_W - 0.02], 0.11, 0.03, 'z', 24)
  b.box('black', [outer - outward * 0.12, BELT_TOP - 0.1, z - HALF_W - 0.34], [0.14, 0.12, 0.08], 0.012)
  // photo-eye on the guide rail
  b.box('graphite', [xc + outward * len * 0.3, BELT_TOP + 0.1, z + HALF_W - 0.03], [0.06, 0.1, 0.05], 0.01)
  b.cyl('yellow', [xc + outward * len * 0.3, BELT_TOP + 0.16, z + HALF_W - 0.03], 0.02, 0.025, 'y', 12)
  // trays travelling on the belt
  for (const tx of trays) {
    b.box('tray', [tx, BELT_TOP + 0.02, z], [0.9, 0.035, 0.58], 0.008)
    b.box('tray', [tx, BELT_TOP + 0.045, z], [0.78, 0.015, 0.46], 0.004)
  }
  // legs for the part that stands outside the machine
  const outsideX = outward > 0 ? Math.max(x0, 4.85) : Math.min(x1, -4.85)
  const legX = outward > 0 ? [outsideX + 0.15, x1 - 0.12] : [x0 + 0.12, outsideX - 0.15]
  for (const lx of legX) {
    for (const sz of [-1, 1]) {
      const top = BELT_TOP - 0.15
      const h = top - (FLOOR_Y + 0.06)
      b.extrusion('alu', [lx, FLOOR_Y + 0.06 + h / 2, z + sz * HALF_W], h, 'y', 0.07)
      b.cyl('aluDark', [lx, FLOOR_Y + 0.03, z + sz * HALF_W], 0.05, 0.06, 'y', 14)
    }
    b.box('alu', [lx, FLOOR_Y + 0.6, z], [0.04, 0.04, 2 * HALF_W], 0.006)
  }
  // supports on the deck for the part inside the machine
  const insideX = outward > 0 ? x0 + 0.2 : x1 - 0.2
  for (const sz of [-1, 1])
    b.box('graphite', [insideX, DECK_Y + 0.025, z + sz * HALF_W], [0.14, 0.05, 0.06], 0.008)
}

const buildLeft = (b: Builder) => conveyor(b, -5.45, -2.95, -1.3, -1, [-5.0, -3.95])
const buildRight = (b: Builder) => conveyor(b, 4.1, 5.45, 0, 1, [4.9])

/** Tray infeed (left) and output conveyor (right), standing through openings in the end guards. */
export function Conveyors() {
  return (
    <group name="conveyor">
      <Static build={buildLeft} />
      <Static build={buildRight} />
      <ContactShadow position={[-5.0, FLOOR_Y + 0.006, -1.3]} size={[3.0, 1.6]} opacity={0.4} />
      <ContactShadow position={[5.0, FLOOR_Y + 0.006, 0]} size={[2.0, 1.6]} opacity={0.4} />
    </group>
  )
}
