import { describe, expect, it, vi } from 'vitest'

vi.mock('../components/WebGLGuard', () => ({ probedRenderer: vi.fn() }))
import { probedRenderer } from '../components/WebGLGuard'
import { metalness, renderQuality } from './quality'

const renderer = (name: string) => vi.mocked(probedRenderer).mockReturnValue(name)

describe('render quality tier', () => {
  it('uses the full tier on a real GPU', () => {
    renderer('ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 Direct3D11 vs_5_0 ps_5_0)')
    expect(renderQuality('')).toBe('high')
  })

  it.each([
    'ANGLE (Google, Vulkan 1.3.0 (SwiftShader Device (Subzero)), SwiftShader driver)',
    'llvmpipe (LLVM 15)',
    'Microsoft Basic Render Driver',
  ])('drops to the lite tier on the software rasteriser %s', (name) => {
    renderer(name)
    expect(renderQuality('')).toBe('lite')
  })

  it('lets ?quality= override the detection in both directions', () => {
    renderer('SwiftShader')
    expect(renderQuality('?quality=high')).toBe('high')
    renderer('NVIDIA')
    expect(renderQuality('?quality=lite')).toBe('lite')
    expect(renderQuality('?quality=bogus')).toBe('high')
  })

  it('keeps metals visible without a light probe by clamping metalness in the lite tier only', () => {
    renderer('SwiftShader')
    expect(metalness(1)).toBeLessThan(0.3)
    expect(metalness(0.1)).toBe(0.1)
    renderer('NVIDIA')
    expect(metalness(1)).toBe(1)
  })
})
