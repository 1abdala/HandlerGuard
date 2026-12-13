import type { ThreeElements } from '@react-three/fiber'

export type V3 = [number, number, number]

interface BoxProps extends Omit<ThreeElements['mesh'], 'position' | 'args' | 'scale'> {
  p?: V3
  s: V3
  c: string
  metal?: number
  rough?: number
  emissive?: string
  ei?: number
  opacity?: number
}

/** Box mesh with a standard PBR material. */
export function Box({
  p = [0, 0, 0],
  s,
  c,
  metal = 0.35,
  rough = 0.6,
  emissive,
  ei = 0,
  opacity = 1,
  ...rest
}: BoxProps) {
  return (
    <mesh position={p} castShadow receiveShadow {...rest}>
      <boxGeometry args={s} />
      <meshStandardMaterial
        color={c}
        metalness={metal}
        roughness={rough}
        emissive={emissive ?? '#000000'}
        emissiveIntensity={ei}
        transparent={opacity < 1}
        opacity={opacity}
      />
    </mesh>
  )
}

interface CylProps extends Omit<ThreeElements['mesh'], 'position' | 'args' | 'scale'> {
  p?: V3
  r: number
  rTop?: number
  h: number
  c: string
  metal?: number
  rough?: number
  emissive?: string
  ei?: number
  seg?: number
}

/** Cylinder (or cone when rTop differs) mesh. */
export function Cyl({
  p = [0, 0, 0],
  r,
  rTop,
  h,
  c,
  metal = 0.5,
  rough = 0.5,
  emissive,
  ei = 0,
  seg = 24,
  ...rest
}: CylProps) {
  return (
    <mesh position={p} castShadow receiveShadow {...rest}>
      <cylinderGeometry args={[rTop ?? r, r, h, seg]} />
      <meshStandardMaterial
        color={c}
        metalness={metal}
        roughness={rough}
        emissive={emissive ?? '#000000'}
        emissiveIntensity={ei}
      />
    </mesh>
  )
}

export const PALETTE = {
  base: '#2a384a',
  deck: '#3a4d65',
  steel: '#8196ae',
  steelDark: '#566a82',
  frame: '#53697f',
  accent: '#e0a526',
  glass: '#8fd3ff',
  dark: '#10161e',
}
