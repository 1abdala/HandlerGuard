/**
 * Values the 3D scene actually rendered on its last frame. Exposed on `window.__handlerGuard` so end-to-end
 * tests can prove the visualisation matches the authoritative simulator snapshot.
 */
export interface SceneProbe {
  frames: number
  armXmm: number
  armZmm: number
  tipY: number
  /** Contactor position: 0 = parked / plunger up, 1 = above the socket / pressing. */
  contactorSlide: number
  contactorPress: number
  gateAngle: number
  trayOffsetXmm: number
  deviceMeshes: number
  /** Draw calls and triangles of the last rendered frame (renderer statistics). */
  drawCalls: number
  triangles: number
  vacuumGlow: number
  /** What the signal tower shows right now. */
  signal: 'off' | 'green' | 'amber' | 'red'
  inspectBeam: boolean
  camera: [number, number, number]
  cameraTarget: [number, number, number]
}

export const sceneProbe: SceneProbe = {
  frames: 0,
  armXmm: 0,
  armZmm: 0,
  tipY: 0,
  contactorSlide: 0,
  contactorPress: 0,
  gateAngle: 0,
  trayOffsetXmm: 0,
  deviceMeshes: 0,
  drawCalls: 0,
  triangles: 0,
  vacuumGlow: 0,
  signal: 'off',
  inspectBeam: false,
  camera: [0, 0, 0],
  cameraTarget: [0, 0, 0],
}
