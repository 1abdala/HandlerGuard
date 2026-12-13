import { Component, type ReactNode } from 'react'

function webglAvailable(): boolean {
  try {
    const canvas = document.createElement('canvas')
    return !!(canvas.getContext('webgl2') ?? canvas.getContext('webgl'))
  } catch {
    return false
  }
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
