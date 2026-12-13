import { Component, type ReactNode } from 'react'

/**
 * Probes WebGL support exactly once per page and releases the probe context straight away. This used to run on every
 * render of the guard; the app re-renders on each simulator snapshot, so it leaked a WebGL context per update until the
 * browser started evicting the OLDEST contexts, which includes the one the 3D scene is drawing with (a blank canvas).
 */
let cachedSupport: boolean | undefined
let cachedRenderer = ''

export function webglAvailable(): boolean {
  if (cachedSupport !== undefined) return cachedSupport
  try {
    const canvas = document.createElement('canvas')
    const gl = (canvas.getContext('webgl2') ?? canvas.getContext('webgl')) as
      WebGLRenderingContext | WebGL2RenderingContext | null
    const info = gl?.getExtension('WEBGL_debug_renderer_info')
    cachedRenderer = info && gl ? String(gl.getParameter(info.UNMASKED_RENDERER_WEBGL)) : ''
    gl?.getExtension('WEBGL_lose_context')?.loseContext()
    cachedSupport = !!gl
  } catch {
    cachedSupport = false
  }
  return cachedSupport
}

/** Name of the GPU / software rasteriser reported by the one-time probe ('' when the browser hides it). */
export function probedRenderer(): string {
  webglAvailable()
  return cachedRenderer
}

/** Test hook: forget the cached probe result. */
export function resetWebglProbeForTests(): void {
  cachedSupport = undefined
  cachedRenderer = ''
}

const Unavailable = ({ reason }: { reason: string }) => (
  <div className="webgl-fallback" role="alert" data-testid="webgl-unavailable">
    <b>3D view unavailable</b>
    <p>{reason}</p>
    <p className="muted">Telemetry, alarms and controls keep working.</p>
  </div>
)

/** Shows a readable message instead of a blank screen when WebGL is missing or the scene crashes. */
export class WebGLGuard extends Component<{ children: ReactNode }, { error: string | null }> {
  state = { error: null as string | null }

  static getDerivedStateFromError(error: Error) {
    return { error: error.message }
  }

  render() {
    if (this.state.error) return <Unavailable reason={this.state.error} />
    if (!webglAvailable()) return <Unavailable reason="This browser or GPU does not support WebGL." />
    return this.props.children
  }
}
