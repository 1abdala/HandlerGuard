import { render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { WebGLGuard, probedRenderer, resetWebglProbeForTests } from './WebGLGuard'

describe('WebGLGuard', () => {
  let getContext: ReturnType<typeof vi.fn>
  let loseContext: ReturnType<typeof vi.fn>

  beforeEach(() => {
    resetWebglProbeForTests()
    loseContext = vi.fn()
    getContext = vi.fn(() => ({
      getExtension: (name: string) =>
        name === 'WEBGL_debug_renderer_info' ? { UNMASKED_RENDERER_WEBGL: 37446 } : { loseContext },
      getParameter: () => 'Mock GPU',
    }))
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(
      getContext as unknown as typeof HTMLCanvasElement.prototype.getContext,
    )
  })
  afterEach(() => vi.restoreAllMocks())

  it('creates ONE probe context no matter how often it re-renders, and releases it', () => {
    // Regression: the app re-renders on every simulator snapshot; one leaked WebGL context per render made the browser
    // evict the 3D scene's own context and the canvas went blank.
    const { rerender } = render(
      <WebGLGuard>
        <p>scene</p>
      </WebGLGuard>,
    )
    for (let i = 0; i < 50; i++) {
      rerender(
        <WebGLGuard>
          <p>scene</p>
        </WebGLGuard>,
      )
    }

    expect(screen.getByText('scene')).toBeInTheDocument()
    expect(getContext).toHaveBeenCalledTimes(1)
    expect(loseContext).toHaveBeenCalledTimes(1)
  })

  it('reports the renderer name from the same single probe', () => {
    expect(probedRenderer()).toBe('Mock GPU')
    expect(probedRenderer()).toBe('Mock GPU')
    expect(getContext).toHaveBeenCalledTimes(1)
  })

  it('shows a readable message instead of the scene when WebGL is not available', () => {
    getContext.mockReturnValue(null)

    render(
      <WebGLGuard>
        <p>scene</p>
      </WebGLGuard>,
    )

    expect(screen.getByTestId('webgl-unavailable')).toHaveTextContent(/does not support WebGL/)
    expect(screen.queryByText('scene')).not.toBeInTheDocument()
  })
})
