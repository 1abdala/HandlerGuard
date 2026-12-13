import { probedRenderer } from '../components/WebGLGuard'

export type Quality = 'high' | 'lite'

/** Software rasterisers (used by CI browsers and remote desktops) cannot afford image-based lighting and big shadow maps. */
const SOFTWARE = /swiftshader|llvmpipe|softpipe|software|basic render/i

/**
 * Rendering tier. `?quality=high|lite` forces one; otherwise software rasterisers get the lighter tier so the scene stays
 * interactive and the end-to-end tests stay fast. Both tiers draw exactly the same machine from the same snapshot.
 */
export function renderQuality(search = typeof location === 'undefined' ? '' : location.search): Quality {
  const forced = new URLSearchParams(search).get('quality')
  if (forced === 'high' || forced === 'lite') return forced
  return SOFTWARE.test(probedRenderer()) ? 'lite' : 'high'
}

/** Metalness that stays visible without a light probe: lite tier clamps it so metals do not render black. */
export const metalness = (value: number): number =>
  renderQuality() === 'lite' ? Math.min(value, 0.22) : value
