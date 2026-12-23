import type {
  DeviceSnapshot,
  DeviceStatus,
  MachineSnapshot,
  MotionFrame,
  MovingDevice,
} from '../types/machine'

/** How far (real time) the picture runs behind the newest data, so there is always recorded motion to draw. */
const DELAY_SEC = 0.2
/** Further behind than this many delays (a hidden tab, a stalled browser): jump instead of fast-forwarding. */
const MAX_LAG = 5
/** Snapshots kept while nothing is drawn (browsers stop drawing hidden tabs but keep receiving data). */
const MAX_SNAPSHOTS = 50

export interface DevicePose {
  x: number
  y: number
  z: number
  tilt: number
  status: DeviceStatus
  location: DeviceSnapshot['location']
}

const lerp = (a: number, b: number, f: number) => a + (b - a) * f

function between(a: MotionFrame, b: MotionFrame, f: number): MotionFrame {
  if (f <= 0 || a === b) return a
  if (f >= 1) return b
  const da = a.device
  const db = b.device
  const device: MovingDevice | null =
    da && db && da.id === db.id
      ? {
          ...da,
          x: lerp(da.x, db.x, f),
          y: lerp(da.y, db.y, f),
          z: lerp(da.z, db.z, f),
          tilt: lerp(da.tilt, db.tilt, f),
        }
      : da
  return {
    ...a,
    t: lerp(a.t, b.t, f),
    armX: lerp(a.armX, b.armX, f),
    armZ: lerp(a.armZ, b.armZ, f),
    trayX: lerp(a.trayX, b.trayX, f),
    trayY: lerp(a.trayY, b.trayY, f),
    contactorSlide: lerp(a.contactorSlide, b.contactorSlide, f),
    contactorPress: lerp(a.contactorPress, b.contactorPress, f),
    gateAngle: lerp(a.gateAngle, b.gateAngle, f),
    device,
  }
}

/**
 * Plays back the motion the simulator recorded, tick by tick, a moment behind the live data. Snapshots arrive about ten times a
 * second, so at 8x a whole lift or descent fits between two of them; drawing a straight line from one to the next would send the
 * arm through the machine. Every pose drawn here lies on the simulator's own path.
 */
export class MotionPlayer {
  private frames: MotionFrame[] = []
  private snapshots: Array<{ t: number; snapshot: MachineSnapshot; devices: Map<string, DeviceSnapshot> }> =
    []
  private session = -1
  private playhead = 0
  private smoothedLag = 0
  private index = 0
  private current: MotionFrame | null = null

  get pose(): MotionFrame | null {
    return this.current
  }

  /** The snapshot that belongs to the moment being drawn: colours must not run ahead of the motion. */
  get snapshot(): MachineSnapshot | null {
    return this.snapshots[0]?.snapshot ?? null
  }

  reset(): void {
    this.frames = []
    this.snapshots = []
    this.current = null
    this.session = -1
  }

  push(snapshot: MachineSnapshot): void {
    const incoming = snapshot.motion
    if (incoming.length === 0) return
    const newest = this.frames[this.frames.length - 1]
    // A reset or a restarted backend begins again at an earlier time.
    if (snapshot.sessionNumber !== this.session || (newest && snapshot.simTime < newest.t - 1e-6)) {
      this.reset()
      this.session = snapshot.sessionNumber
    }
    const last = this.frames[this.frames.length - 1]?.t ?? -Infinity
    for (const f of incoming) if (f.t > last + 1e-6) this.frames.push(f)
    this.snapshots.push({
      t: snapshot.simTime,
      snapshot,
      devices: new Map(snapshot.devices.map((d) => [d.id, d])),
    })
    if (this.snapshots.length > MAX_SNAPSHOTS) {
      this.playhead = this.frames[this.frames.length - 1].t
      this.locate()
    }
    if (!this.current) {
      this.playhead = this.frames[this.frames.length - 1].t
      this.smoothedLag = 0
      this.locate()
    }
  }

  /** Moves the picture on by `dt` real seconds and returns what to draw. */
  advance(dt: number): MotionFrame | null {
    const live = this.snapshots[this.snapshots.length - 1]?.snapshot
    if (!live || this.frames.length === 0) return null
    const newest = this.frames[this.frames.length - 1].t
    const speed = live.speedMultiplier
    const wanted = live.mode === 'Running' ? DELAY_SEC * speed : 0
    const lag = newest - this.playhead
    if (lag > MAX_LAG * DELAY_SEC * speed) {
      this.playhead = newest - wanted
      this.smoothedLag = wanted
    } else {
      // Data arrives in steps, so the lag is smoothed before it corrects the playback speed; otherwise the motion would pulse.
      this.smoothedLag += (lag - this.smoothedLag) * (1 - Math.exp(-dt * 3))
      const error = (this.smoothedLag - wanted) / (DELAY_SEC * speed)
      const rate = wanted === 0 ? 1 : 1 + Math.max(-0.5, Math.min(0.5, 0.5 * error))
      this.playhead = Math.min(newest, this.playhead + dt * speed * rate)
    }
    this.locate()
    return this.current
  }

  /** Where a device is at the moment being drawn, or null when it is not in the machine (yet). */
  device(id: string): DevicePose | null {
    const pose = this.current
    if (!pose) return null
    if (pose.device?.id === id) return pose.device
    const base = this.snapshots[0]
    // It may have come to rest after that snapshot: its last recorded position is then the right one.
    for (let i = this.index; i >= 0 && this.frames[i].t > base.t; i--) {
      const d = this.frames[i].device
      if (d?.id === id) return d
    }
    const d = base.devices.get(id)
    if (!d) return null
    // Devices in the tray travel with the tray.
    const inTray = d.location === 'Tray'
    return {
      x: d.x + (inTray ? pose.trayX - base.snapshot.tray.offsetX : 0),
      y: d.y + (inTray ? pose.trayY - base.snapshot.tray.offsetY : 0),
      z: d.z,
      tilt: 0,
      status: d.status,
      location: d.location,
    }
  }

  private locate(): void {
    // Keep one snapshot at or before the playhead, and the frames from there on.
    while (this.snapshots.length > 1 && this.snapshots[1].t <= this.playhead + 1e-6) this.snapshots.shift()
    const keepFrom = Math.min(this.snapshots[0].t, this.playhead)
    let drop = 0
    while (drop < this.frames.length - 1 && this.frames[drop + 1].t <= keepFrom) drop++
    if (drop > 0) this.frames.splice(0, drop)

    let i = 0
    while (i < this.frames.length - 1 && this.frames[i + 1].t <= this.playhead + 1e-9) i++
    this.index = i
    const a = this.frames[i]
    const b = this.frames[Math.min(i + 1, this.frames.length - 1)]
    this.current = between(a, b, b.t > a.t ? (this.playhead - a.t) / (b.t - a.t) : 0)
  }
}

/** The one player behind the 3D scene. */
export const motion = new MotionPlayer()
