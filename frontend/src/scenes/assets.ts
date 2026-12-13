import * as THREE from 'three'
import { renderQuality } from './quality'

/**
 * Shared materials and procedurally generated textures for the 3D twin. Nothing is loaded from the network: every
 * texture is drawn on a canvas, so the scene has no external assets and no licensing questions.
 *
 * The assets are created lazily and released with `disposeAssets()` when the scene unmounts.
 */

export type MatKey =
  | 'alu'
  | 'aluDark'
  | 'steel'
  | 'graphite'
  | 'black'
  | 'white'
  | 'grey'
  | 'yellow'
  | 'rubber'
  | 'brass'
  | 'pcb'
  | 'tray'
  | 'hazard'
  | 'glass'
  | 'mesh'

interface Spec {
  color: string
  metalness: number
  roughness: number
  envMapIntensity?: number
}

const SPECS: Record<Exclude<MatKey, 'glass' | 'mesh' | 'hazard'>, Spec> = {
  alu: { color: '#c3c8ce', metalness: 0.95, roughness: 0.4, envMapIntensity: 1 },
  aluDark: { color: '#8b929a', metalness: 0.9, roughness: 0.5, envMapIntensity: 0.9 },
  steel: { color: '#dfe3e8', metalness: 1, roughness: 0.2, envMapIntensity: 1.1 },
  graphite: { color: '#2d3137', metalness: 0.55, roughness: 0.5, envMapIntensity: 0.8 },
  black: { color: '#15171a', metalness: 0.25, roughness: 0.6, envMapIntensity: 0.6 },
  white: { color: '#e9ecef', metalness: 0.1, roughness: 0.5, envMapIntensity: 0.7 },
  grey: { color: '#c3c8ce', metalness: 0.15, roughness: 0.55, envMapIntensity: 0.7 },
  yellow: { color: '#f0b400', metalness: 0.1, roughness: 0.48, envMapIntensity: 0.7 },
  rubber: { color: '#1c1e21', metalness: 0, roughness: 0.92, envMapIntensity: 0.3 },
  brass: { color: '#d8b04a', metalness: 1, roughness: 0.3, envMapIntensity: 1 },
  pcb: { color: '#1d6b43', metalness: 0.2, roughness: 0.55, envMapIntensity: 0.5 },
  tray: { color: '#202226', metalness: 0.05, roughness: 0.85, envMapIntensity: 0.3 },
}

interface Assets {
  materials: Map<MatKey, THREE.Material>
  textures: THREE.Texture[]
  floor: THREE.CanvasTexture
  blob: THREE.CanvasTexture
  badge: THREE.CanvasTexture
}

let assets: Assets | null = null

function canvas(w: number, h: number): [HTMLCanvasElement, CanvasRenderingContext2D] {
  const c = document.createElement('canvas')
  c.width = w
  c.height = h
  const ctx = c.getContext('2d')
  if (!ctx) throw new Error('2D canvas is not available')
  return [c, ctx]
}

function track(a: THREE.Texture[], t: THREE.CanvasTexture, srgb = true): THREE.CanvasTexture {
  t.colorSpace = srgb ? THREE.SRGBColorSpace : THREE.NoColorSpace
  t.anisotropy = 2
  a.push(t)
  return t
}

/** White wire on black: used as the alpha map of the safety-guard mesh (white = wire = opaque). */
function meshTexture(textures: THREE.Texture[]): THREE.CanvasTexture {
  const [c, g] = canvas(64, 64)
  g.fillStyle = '#000'
  g.fillRect(0, 0, 64, 64)
  g.fillStyle = '#fff'
  g.fillRect(0, 0, 64, 6)
  g.fillRect(0, 0, 6, 64)
  const t = new THREE.CanvasTexture(c)
  t.wrapS = t.wrapT = THREE.RepeatWrapping
  return track(textures, t, false)
}

function hazardTexture(textures: THREE.Texture[]): THREE.CanvasTexture {
  const [c, g] = canvas(128, 128)
  g.fillStyle = '#f0b400'
  g.fillRect(0, 0, 128, 128)
  g.fillStyle = '#17181a'
  for (let i = -2; i < 4; i++) {
    g.beginPath()
    g.moveTo(i * 64, 128)
    g.lineTo(i * 64 + 32, 128)
    g.lineTo(i * 64 + 32 + 128, 0)
    g.lineTo(i * 64 + 128, 0)
    g.closePath()
    g.fill()
  }
  const t = new THREE.CanvasTexture(c)
  t.wrapS = t.wrapT = THREE.RepeatWrapping
  return track(textures, t)
}

/** Large, low-contrast floor tiles that fade into the backdrop. */
function floorTexture(textures: THREE.Texture[]): THREE.CanvasTexture {
  const [c, g] = canvas(256, 256)
  g.fillStyle = '#d3d7dc'
  g.fillRect(0, 0, 256, 256)
  g.fillStyle = '#c9ced4'
  g.fillRect(0, 0, 128, 128)
  g.fillRect(128, 128, 128, 128)
  g.strokeStyle = 'rgba(120,128,138,0.28)'
  g.lineWidth = 2
  g.strokeRect(1, 1, 254, 254)
  g.beginPath()
  g.moveTo(128, 0)
  g.lineTo(128, 256)
  g.moveTo(0, 128)
  g.lineTo(256, 128)
  g.stroke()
  const t = new THREE.CanvasTexture(c)
  t.wrapS = t.wrapT = THREE.RepeatWrapping
  t.repeat.set(14, 14)
  return track(textures, t)
}

/** Soft radial falloff used as a cheap ambient-occlusion / contact shadow under objects. */
function blobTexture(textures: THREE.Texture[]): THREE.CanvasTexture {
  const [c, g] = canvas(128, 128)
  const grad = g.createRadialGradient(64, 64, 4, 64, 64, 64)
  grad.addColorStop(0, 'rgba(0,0,0,1)')
  grad.addColorStop(0.55, 'rgba(0,0,0,0.55)')
  grad.addColorStop(1, 'rgba(0,0,0,0)')
  g.fillStyle = grad
  g.fillRect(0, 0, 128, 128)
  return track(textures, new THREE.CanvasTexture(c), false)
}

/** Manufacturer-style nameplate on the cabinet. */
function badgeTexture(textures: THREE.Texture[]): THREE.CanvasTexture {
  const [c, g] = canvas(512, 128)
  g.fillStyle = '#1f2328'
  g.fillRect(0, 0, 512, 128)
  g.fillStyle = '#f0b400'
  g.fillRect(0, 0, 14, 128)
  g.fillStyle = '#eef1f4'
  g.font = '700 54px "DejaVu Sans", Arial, sans-serif'
  g.textBaseline = 'middle'
  g.fillText('HANDLERGUARD', 36, 46)
  g.fillStyle = '#9aa3ad'
  g.font = '500 25px "DejaVu Sans", Arial, sans-serif'
  g.fillText('HG-300  ·  TEST HANDLER  ·  SIMULATED', 38, 98)
  return track(textures, new THREE.CanvasTexture(c))
}

function create(): Assets {
  const textures: THREE.Texture[] = []
  const materials = new Map<MatKey, THREE.Material>()
  // Without the light probe (lite tier) fully metallic surfaces would render black, so they become satin paint instead.
  const lite = renderQuality() === 'lite'
  for (const [key, s] of Object.entries(SPECS) as Array<[keyof typeof SPECS, Spec]>) {
    materials.set(
      key,
      lite
        ? // Diffuse-only shading is several times cheaper than PBR on a software rasteriser.
          new THREE.MeshLambertMaterial({ color: s.color })
        : new THREE.MeshStandardMaterial({
            color: s.color,
            metalness: s.metalness,
            roughness: s.roughness,
            envMapIntensity: s.envMapIntensity ?? 1,
          }),
    )
  }
  const hazard = hazardTexture(textures)
  materials.set(
    'hazard',
    lite
      ? new THREE.MeshLambertMaterial({ map: hazard })
      : new THREE.MeshStandardMaterial({ map: hazard, roughness: 0.55, metalness: 0.05 }),
  )
  materials.set(
    'glass',
    new THREE.MeshLambertMaterial({
      color: '#d8ecf7',
      transparent: true,
      opacity: 0.16,
      depthWrite: false,
      side: THREE.DoubleSide,
    }),
  )
  materials.set(
    'mesh',
    new THREE.MeshLambertMaterial({
      color: '#0d0e10',
      alphaMap: meshTexture(textures),
      transparent: true,
      side: THREE.DoubleSide,
      depthWrite: false,
    }),
  )
  return {
    materials,
    textures,
    floor: floorTexture(textures),
    blob: blobTexture(textures),
    badge: badgeTexture(textures),
  }
}

export function getAssets(): Assets {
  assets ??= create()
  return assets
}

export function mat(key: MatKey): THREE.Material {
  const m = getAssets().materials.get(key)
  if (!m) throw new Error(`unknown material ${key}`)
  return m
}

/** Releases every shared GPU resource. The next `getAssets()` call recreates them. */
export function disposeAssets(): void {
  if (!assets) return
  assets.materials.forEach((m) => m.dispose())
  assets.textures.forEach((t) => t.dispose())
  assets = null
}
